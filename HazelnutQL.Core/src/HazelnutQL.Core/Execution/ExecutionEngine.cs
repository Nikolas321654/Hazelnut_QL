using System.Collections;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Execution;

public class ExecutionEngine
{
    internal static readonly ExecutionEngine Default = new();

    private sealed class NonNullViolationException : Exception;

    private readonly record struct CompletedValue(object? Value, bool Failed)
    {
        public static CompletedValue Null => new(null, false);
        public static CompletedValue Failure => new(null, true);
        public static CompletedValue FromValue(object? value) => new(value, false);
    }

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
        cancellationToken.ThrowIfCancellationRequested();

        ObjectType? rootType = operation.Operation == OperationType.Query ? schema.Query : schema.Mutation;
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

        Dictionary<string, FragmentDefinitionNode> fragments = new(StringComparer.Ordinal);
        foreach (IDefinitionNode definition in document.Definitions)
        {
            if (definition is FragmentDefinitionNode frag)
            {
                fragments.TryAdd(frag.Name, frag);
            }
        }

        List<GraphQLError> errors = [];
        Lock errorLock = new();

        Dictionary<string, List<FieldNode>> groupedFields;
        try
        {
            groupedFields = FieldCollector.CollectFields(
                schema,
                rootType,
                operation.SelectionSet,
                fragments,
                variables,
                new HashSet<string>(StringComparer.Ordinal));
        }
        catch (FormatException ex)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = [new GraphQLError(ex.Message, [operation.Location])]
            };
        }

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
            cancellationToken.ThrowIfCancellationRequested();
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
        List<string> keys = [.. groupedFields.Keys];
        Task<object?>[] tasks = new Task<object?>[keys.Count];

        for (int i = 0; i < keys.Count; i++)
        {
            string responseKey = keys[i];
            List<FieldNode> fieldNodes = groupedFields[responseKey];
            IReadOnlyList<object> fieldPath = AppendPath(path, responseKey);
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

        object?[] completedValues = await Task.WhenAll(tasks).ConfigureAwait(false);

        Dictionary<string, object?> result = new(keys.Count, StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            result[keys[i]] = completedValues[i];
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
        Dictionary<string, object?> result = new(groupedFields.Count, StringComparer.Ordinal);

        foreach ((string responseKey, List<FieldNode> fieldNodes) in groupedFields)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<object> fieldPath = AppendPath(path, responseKey);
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
        cancellationToken.ThrowIfCancellationRequested();
        FieldNode primaryNode = fieldNodes[0];

        if (!parentType.Fields.TryGetValue(primaryNode.Name, out FieldDefinition? fieldDef))
        {
            RecordError(errors, errorLock, $"Field '{primaryNode.Name}' does not exist on type '{parentType.Name}'.",
                primaryNode.Location, path);
            return null;
        }

        bool isNonNull = fieldDef.Type is NonNullType;
        object? resolvedValue;

        try
        {
            Dictionary<string, object?> coercedArgs = BuildArguments(fieldDef, primaryNode.Arguments, variables);
            if (fieldDef.Resolver is not null)
            {
                ResolveFieldContext context = new()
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

            if (isNonNull)
            {
                throw new NonNullViolationException();
            }

            return null;
        }

        CompletedValue completed = await CompleteValueAsync(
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

        return completed.Value;
    }

    private static async Task<CompletedValue> CompleteValueAsync(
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
            if (ValueCoercer.IsNull(result))
            {
                RecordError(
                    errors,
                    errorLock,
                    $"Cannot return null for non-nullable field '{fieldNodes[0].Name}'.",
                    fieldNodes[0].Location,
                    path);
                throw new NonNullViolationException();
            }

            CompletedValue completed = await CompleteValueAsync(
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

            if (completed.Value is null)
            {
                if (!completed.Failed)
                {
                    RecordError(
                        errors,
                        errorLock,
                        $"Cannot return null for non-nullable field '{fieldNodes[0].Name}'.",
                        fieldNodes[0].Location,
                        path);
                }

                throw new NonNullViolationException();
            }

            return completed;
        }

        if (ValueCoercer.IsNull(result))
        {
            return CompletedValue.Null;
        }

        switch (fieldType)
        {
            case ScalarType scalar:
                try
                {
                    return CompletedValue.FromValue(scalar.Serialize(result));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    RecordError(errors, errorLock, ex.Message, fieldNodes[0].Location, path);
                    return CompletedValue.Failure;
                }

            case ListType listType:
                return await CompleteListValueAsync(
                    schema,
                    listType,
                    fieldNodes,
                    result!,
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
                    result!,
                    fragments,
                    variables,
                    path,
                    errors,
                    errorLock,
                    cancellationToken).ConfigureAwait(false);

            case UnionType unionType:
                ObjectType? resolvedType;
                try
                {
                    resolvedType = unionType.ResolveType(result!);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    RecordError(errors, errorLock, ex.Message, fieldNodes[0].Location, path);
                    return CompletedValue.Failure;
                }

                if (resolvedType is null || !unionType.Contains(resolvedType))
                {
                    RecordError(
                        errors,
                        errorLock,
                        $"Runtime type could not be resolved for union '{unionType.Name}'.",
                        fieldNodes[0].Location,
                        path);
                    return CompletedValue.Failure;
                }

                return await CompleteObjectValueAsync(
                    schema,
                    resolvedType,
                    fieldNodes,
                    result!,
                    fragments,
                    variables,
                    path,
                    errors,
                    errorLock,
                    cancellationToken).ConfigureAwait(false);

            default:
                RecordError(
                    errors,
                    errorLock,
                    $"Unsupported output type '{fieldType.Name}'.",
                    fieldNodes[0].Location,
                    path);
                return CompletedValue.Failure;
        }
    }

    private static async Task<CompletedValue> CompleteListValueAsync(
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
        if (result is JsonElement json)
        {
            if (json.ValueKind != JsonValueKind.Array)
            {
                RecordError(
                    errors,
                    errorLock,
                    $"Expected an enumerable value for list field '{fieldNodes[0].Name}'.",
                    fieldNodes[0].Location,
                    path);
                return CompletedValue.Failure;
            }

            List<object?> jsonItems = new(json.GetArrayLength());
            int jsonIndex = 0;
            foreach (JsonElement elem in json.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<object> itemPath = AppendPath(path, jsonIndex);
                try
                {
                    CompletedValue completedItem = await CompleteValueAsync(
                        schema,
                        listType.ElementType,
                        fieldNodes,
                        elem,
                        fragments,
                        variables,
                        itemPath,
                        errors,
                        errorLock,
                        cancellationToken).ConfigureAwait(false);
                    jsonItems.Add(completedItem.Value);
                }
                catch (NonNullViolationException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return CompletedValue.Failure;
                }

                jsonIndex++;
            }

            return CompletedValue.FromValue(jsonItems);
        }

        if (result is not IEnumerable enumerable || result is string)
        {
            RecordError(
                errors,
                errorLock,
                $"Expected an enumerable value for list field '{fieldNodes[0].Name}'.",
                fieldNodes[0].Location,
                path);
            return CompletedValue.Failure;
        }

        List<object?> items = [];
        int index = 0;
        IEnumerator enumerator;
        try
        {
            enumerator = enumerable.GetEnumerator();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            RecordError(errors, errorLock, ex.Message, fieldNodes[0].Location, path);
            return CompletedValue.Failure;
        }

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool hasNext;
                object? item;
                try
                {
                    hasNext = enumerator.MoveNext();
                    if (!hasNext)
                    {
                        break;
                    }

                    item = enumerator.Current;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    RecordError(errors, errorLock, ex.Message, fieldNodes[0].Location, path);
                    return CompletedValue.Failure;
                }

                IReadOnlyList<object> itemPath = AppendPath(path, index);
                try
                {
                    CompletedValue completedItem = await CompleteValueAsync(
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
                    items.Add(completedItem.Value);
                }
                catch (NonNullViolationException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return CompletedValue.Failure;
                }

                index++;
            }
        }
        finally
        {
            if (enumerator is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        return CompletedValue.FromValue(items);
    }

    private static async Task<CompletedValue> CompleteObjectValueAsync(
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
        SelectionSetNode mergedSelectionSet = MergeSelectionSets(fieldNodes);
        Dictionary<string, List<FieldNode>> groupedSubfields;
        try
        {
            groupedSubfields = FieldCollector.CollectFields(
                schema,
                objectType,
                mergedSelectionSet,
                fragments,
                variables,
                new HashSet<string>(StringComparer.Ordinal),
                path.Count);
        }
        catch (FormatException ex)
        {
            RecordError(errors, errorLock, ex.Message, fieldNodes[0].Location, path);
            return CompletedValue.Failure;
        }

        try
        {
            Dictionary<string, object?> obj = await ExecuteFieldsParallelAsync(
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
            return CompletedValue.FromValue(obj);
        }
        catch (NonNullViolationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CompletedValue.Failure;
        }
    }

    private static SelectionSetNode MergeSelectionSets(List<FieldNode> fieldNodes)
    {
        if (fieldNodes.Count == 1 && fieldNodes[0].SelectionSet is not null)
        {
            return fieldNodes[0].SelectionSet!;
        }

        List<ISelectionNode> selections = [];

        foreach (FieldNode node in fieldNodes)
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
        Dictionary<string, object?> result = new(StringComparer.Ordinal);
        HashSet<string> provided = new(StringComparer.Ordinal);

        foreach (ArgumentNode argNode in argumentNodes)
        {
            if (!fieldDef.Arguments.TryGetValue(argNode.Name, out ArgumentDefinition? argDef))
            {
                continue;
            }

            if (ValueCoercer.TryEvaluateArgumentValue(
                argNode.Value,
                argDef.Type,
                variables,
                argNode.Name,
                out object? coercedValue))
            {
                provided.Add(argNode.Name);
                result[argNode.Name] = coercedValue;
            }
        }

        foreach ((string name, ArgumentDefinition argDef) in fieldDef.Arguments)
        {
            if (!provided.Contains(name) && argDef.HasDefaultValue)
            {
                result[name] = ValueCoercer.CoerceRuntimeValue(argDef.Type, argDef.DefaultValue, name);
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
            return dict.TryGetValue(fieldName, out object? value) ? value : null;
        }

        return null;
    }

    private static IReadOnlyList<object> AppendPath(IReadOnlyList<object> path, object segment)
    {
        object[] next = new object[path.Count + 1];
        for (int i = 0; i < path.Count; i++)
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
