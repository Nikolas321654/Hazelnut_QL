using System.Collections;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Execution;

public class ExecutionEngine
{
    private sealed class NonNullViolationException : Exception;

    public async Task<ExecutionResult> ExecuteAsync(
        Schema.Schema schema,
        DocumentNode document,
        OperationDefinitionNode operation,
        IReadOnlyDictionary<string, object?> variables,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(variables);

        var rootType = operation.Operation == OperationType.Query ? schema.Query : schema.Mutation;
        if (rootType is null)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors =
                [
                    new GraphQLError($"Schema does not define a {operation.Operation} root type.", [operation.Location])
                ]
            };
        }

        var fragments = document.Definitions
            .OfType<FragmentDefinitionNode>()
            .ToDictionary(f => f.Name, StringComparer.Ordinal);

        var errors = new List<GraphQLError>();
        var errorLock = new Lock();

        var groupedFields = FieldCollector.CollectFields(
            schema,
            rootType,
            operation.SelectionSet,
            fragments,
            variables,
            new HashSet<string>(StringComparer.Ordinal));

        IReadOnlyDictionary<string, object?>? data;
        try
        {
            data = operation.Operation == OperationType.Mutation
                ? await ExecuteFieldsSeriallyAsync(schema, rootType, null, groupedFields, fragments, variables, [],
                    errors, errorLock, cancellationToken).ConfigureAwait(false)
                : await ExecuteFieldsParallelAsync(schema, rootType, null, groupedFields, fragments, variables, [],
                    errors, errorLock, cancellationToken).ConfigureAwait(false);
        }
        catch (NonNullViolationException)
        {
            data = null;
        }

        return new ExecutionResult
        {
            Data = data,
            Errors = errors
        };
    }

    private static async Task<Dictionary<string, object?>> ExecuteFieldsParallelAsync(
        Schema.Schema schema,
        ObjectType parentType,
        object? source,
        Dictionary<string, List<FieldNode>> groupedFields,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
        IReadOnlyList<object> path,
        List<GraphQLError> errors,
        Lock errorLock,
        CancellationToken cancellationToken)
    {
        var keys = groupedFields.Keys.ToList();
        var tasks = new Task<object?>[keys.Count];

        for (var i = 0; i < keys.Count; i++)
        {
            var responseKey = keys[i];
            var fieldNodes = groupedFields[responseKey];
            var fieldPath = AppendPath(path, responseKey);
            tasks[i] = ExecuteFieldAsync(
                schema,
                parentType,
                source,
                fieldNodes,
                fragments,
                variables,
                fieldPath,
                errors,
                errorLock,
                cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);

        var result = new Dictionary<string, object?>(keys.Count, StringComparer.Ordinal);
        for (var i = 0; i < keys.Count; i++)
        {
            result[keys[i]] = tasks[i].Result;
        }

        return result;
    }

    private static async Task<Dictionary<string, object?>> ExecuteFieldsSeriallyAsync(
        Schema.Schema schema,
        ObjectType parentType,
        object? source,
        Dictionary<string, List<FieldNode>> groupedFields,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
        IReadOnlyList<object> path,
        List<GraphQLError> errors,
        Lock errorLock,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, object?>(groupedFields.Count, StringComparer.Ordinal);

        foreach (var (responseKey, fieldNodes) in groupedFields)
        {
            var fieldPath = AppendPath(path, responseKey);
            result[responseKey] = await ExecuteFieldAsync(
                schema,
                parentType,
                source,
                fieldNodes,
                fragments,
                variables,
                fieldPath,
                errors,
                errorLock,
                cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<object?> ExecuteFieldAsync(
        Schema.Schema schema,
        ObjectType parentType,
        object? source,
        List<FieldNode> fieldNodes,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
        IReadOnlyList<object> path,
        List<GraphQLError> errors,
        Lock errorLock,
        CancellationToken cancellationToken)
    {
        var primaryNode = fieldNodes[0];

        if (!parentType.Fields.TryGetValue(primaryNode.Name, out var fieldDef))
        {
            RecordError(errors, errorLock, $"Field '{primaryNode.Name}' does not exist on type '{parentType.Name}'.",
                primaryNode.Location, path);
            return null;
        }

        var isNonNull = fieldDef.Type is NonNullType;
        object? resolvedValue;

        try
        {
            var coercedArgs = BuildArguments(fieldDef, primaryNode.Arguments, variables);
            if (fieldDef.Resolver is not null)
            {
                var context = new ResolveFieldContext
                {
                    Source = source,
                    Arguments = coercedArgs,
                    CancellationToken = cancellationToken
                };
                resolvedValue = await fieldDef.Resolver(context).ConfigureAwait(false);
            }
            else
            {
                resolvedValue = ResolveDefault(source, primaryNode.Name);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordError(errors, errorLock, ex.Message, primaryNode.Location, path);

            return isNonNull ? throw new NonNullViolationException() : null;
        }

        return await CompleteValueAsync(
            schema,
            fieldDef.Type,
            fieldNodes,
            resolvedValue,
            fragments,
            variables,
            path,
            errors,
            errorLock,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<object?> CompleteValueAsync(
        Schema.Schema schema,
        IGraphQLType fieldType,
        List<FieldNode> fieldNodes,
        object? result,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
        IReadOnlyList<object> path,
        List<GraphQLError> errors,
        Lock errorLock,
        CancellationToken cancellationToken)
    {
        if (fieldType is NonNullType nonNull)
        {
            try
            {
                var completed = await CompleteValueAsync(
                    schema,
                    nonNull.InnerType,
                    fieldNodes,
                    result,
                    fragments,
                    variables,
                    path,
                    errors,
                    errorLock,
                    cancellationToken).ConfigureAwait(false);

                if (completed is null)
                {
                    RecordError(
                        errors,
                        errorLock,
                        $"Cannot return null for non-nullable field '{fieldNodes[0].Name}'.",
                        fieldNodes[0].Location,
                        path);
                    throw new NonNullViolationException();
                }

                return completed;
            }
            catch (NonNullViolationException)
            {
                throw;
            }
        }

        if (result is null)
        {
            return null;
        }

        switch (fieldType)
        {
            case ScalarType scalar:
                try
                {
                    return scalar.Serialize(result);
                }
                catch (Exception ex)
                {
                    RecordError(errors, errorLock, ex.Message, fieldNodes[0].Location, path);
                    return null;
                }

            case ListType listType:
                return await CompleteListValueAsync(
                    schema,
                    listType,
                    fieldNodes,
                    result,
                    fragments,
                    variables,
                    path,
                    errors,
                    errorLock,
                    cancellationToken).ConfigureAwait(false);

            case ObjectType objectType:
                return await CompleteObjectValueAsync(
                    schema,
                    objectType,
                    fieldNodes,
                    result,
                    fragments,
                    variables,
                    path,
                    errors,
                    errorLock,
                    cancellationToken).ConfigureAwait(false);

            case UnionType unionType:
                var resolvedType = unionType.ResolveType(result);
                if (resolvedType is null || !unionType.Contains(resolvedType))
                {
                    RecordError(
                        errors,
                        errorLock,
                        $"Runtime type could not be resolved for union '{unionType.Name}'.",
                        fieldNodes[0].Location,
                        path);
                    return null;
                }

                return await CompleteObjectValueAsync(
                    schema,
                    resolvedType,
                    fieldNodes,
                    result,
                    fragments,
                    variables,
                    path,
                    errors,
                    errorLock,
                    cancellationToken).ConfigureAwait(false);

            default:
                RecordError(errors, errorLock, $"Unsupported output type '{fieldType.Name}'.", fieldNodes[0].Location,
                    path);
                return null;
        }
    }

    private static async Task<object?> CompleteListValueAsync(
        Schema.Schema schema,
        ListType listType,
        List<FieldNode> fieldNodes,
        object result,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
        IReadOnlyList<object> path,
        List<GraphQLError> errors,
        Lock errorLock,
        CancellationToken cancellationToken)
    {
        if (result is not IEnumerable enumerable || result is string)
        {
            RecordError(
                errors,
                errorLock,
                $"Expected an enumerable value for list field '{fieldNodes[0].Name}'.",
                fieldNodes[0].Location,
                path);
            return null;
        }

        var items = new List<object?>();
        var index = 0;
        foreach (var item in enumerable)
        {
            var itemPath = AppendPath(path, index);
            try
            {
                var completedItem = await CompleteValueAsync(
                    schema,
                    listType.ElementType,
                    fieldNodes,
                    item,
                    fragments,
                    variables,
                    itemPath,
                    errors,
                    errorLock,
                    cancellationToken).ConfigureAwait(false);
                items.Add(completedItem);
            }
            catch (NonNullViolationException)
            {
                return null;
            }

            index++;
        }

        return items;
    }

    private static async Task<object?> CompleteObjectValueAsync(
        Schema.Schema schema,
        ObjectType objectType,
        List<FieldNode> fieldNodes,
        object result,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        IReadOnlyDictionary<string, object?> variables,
        IReadOnlyList<object> path,
        List<GraphQLError> errors,
        Lock errorLock,
        CancellationToken cancellationToken)
    {
        var mergedSelectionSet = MergeSelectionSets(fieldNodes);
        var groupedSubfields = FieldCollector.CollectFields(
            schema,
            objectType,
            mergedSelectionSet,
            fragments,
            variables,
            new HashSet<string>(StringComparer.Ordinal),
            path.Count);

        try
        {
            return await ExecuteFieldsParallelAsync(
                schema,
                objectType,
                result,
                groupedSubfields,
                fragments,
                variables,
                path,
                errors,
                errorLock,
                cancellationToken).ConfigureAwait(false);
        }
        catch (NonNullViolationException)
        {
            return null;
        }
    }

    private static SelectionSetNode MergeSelectionSets(List<FieldNode> fieldNodes)
    {
        var selections = new List<AST.Interfaces.ISelectionNode>();
        
        foreach (var node in fieldNodes)
        {
            if (node.SelectionSet is not null)
            {
                selections.AddRange(node.SelectionSet.Selections);
            }
        }

        return new SelectionSetNode
        {
            Location = fieldNodes[0].SelectionSet?.Location ?? fieldNodes[0].Location,
            Selections = selections
        };
    }

    private static Dictionary<string, object?> BuildArguments(
        FieldDefinition fieldDef,
        IReadOnlyList<ArgumentNode> argumentNodes,
        IReadOnlyDictionary<string, object?> variables)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var provided = new HashSet<string>(StringComparer.Ordinal);

        foreach (var argNode in argumentNodes)
        {
            if (!fieldDef.Arguments.TryGetValue(argNode.Name, out var argDef))
            {
                continue;
            }

            provided.Add(argNode.Name);
            result[argNode.Name] = ValueCoercer.EvaluateAstValue(argNode.Value, argDef.Type, variables, argNode.Name);
        }

        foreach (var (name, argDef) in fieldDef.Arguments)
        {
            if (!provided.Contains(name) && argDef.HasDefaultValue)
            {
                result[name] = argDef.DefaultValue;
            }
        }

        return result;
    }

    private static object? ResolveDefault(object? source, string fieldName)
    {
        if (source is IReadOnlyDictionary<string, object?> readOnlyDict)
        {
            return readOnlyDict.GetValueOrDefault(fieldName);
        }

        if (source is IDictionary<string, object?> dict)
        {
            return dict.TryGetValue(fieldName, out var value) ? value : null;
        }

        return null;
    }

    private static IReadOnlyList<object> AppendPath(IReadOnlyList<object> path, object segment)
    {
        var next = new object[path.Count + 1];
        for (var i = 0; i < path.Count; i++)
        {
            next[i] = path[i];
        }

        next[path.Count] = segment;
        return next;
    }

    private static void RecordError(
        List<GraphQLError> errors,
        Lock errorLock,
        string message,
        SourceLocation location,
        IReadOnlyList<object> path)
    {
        lock (errorLock)
        {
            errors.Add(new GraphQLError(message, [location], path));
        }
    }
}
