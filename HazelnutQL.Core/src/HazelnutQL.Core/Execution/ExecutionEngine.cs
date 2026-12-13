using System.Collections;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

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

    private sealed class ExecutionContext(
        Schema schema,
        IReadOnlyDictionary<string, FragmentDefinitionNode> fragments,
        CoercedVariables variables,
        ExecutionLimits limits,
        CancellationToken cancellationToken)
    {
        public Schema Schema { get; } = schema;
        public IReadOnlyDictionary<string, FragmentDefinitionNode> Fragments { get; } = fragments;
        public CoercedVariables Variables { get; } = variables;
        public ExecutionLimits Limits { get; } = limits;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public List<GraphQLError> Errors { get; } = [];

        public ExecutionContext CreateBranch() =>
            new(Schema, Fragments, Variables, Limits, CancellationToken);

        public void RecordError(string message, SourceLocation location, IReadOnlyList<object> path) =>
            Errors.Add(new GraphQLError(message, [location], path));
    }

    internal async Task<ExecutionResult> ExecuteAsync(
        Schema schema,
        DocumentNode document,
        OperationDefinitionNode operation,
        CoercedVariables variables,
        ExecutionLimits? limits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(variables);
        cancellationToken.ThrowIfCancellationRequested();

        ExecutionLimits effectiveLimits = limits ?? ExecutionLimits.Default;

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

        ExecutionContext context = new(schema, fragments, variables, effectiveLimits, cancellationToken);

        Dictionary<string, List<FieldNode>> groupedFields;
        try
        {
            groupedFields = FieldCollector.CollectFields(
                schema,
                rootType,
                operation.SelectionSet,
                fragments,
                variables,
                new HashSet<string>(StringComparer.Ordinal),
                0,
                effectiveLimits.MaxExpandedDepth);
        }
        catch (GraphQLRequestException ex)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = [new GraphQLError(ex.Message, [ex.Location ?? operation.Location])]
            };
        }
        catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = [new GraphQLError(ExecutionErrorHelper.NormalizeErrorMessage(ex), [operation.Location])]
            };
        }

        IReadOnlyDictionary<string, object?>? data;
        try
        {
            data = operation.Operation == OperationType.Mutation
                ? await ExecuteFieldsSeriallyAsync(context, rootType, null, groupedFields, []).ConfigureAwait(false)
                : await ExecuteFieldsParallelAsync(context, rootType, null, groupedFields, []).ConfigureAwait(false);
        }
        catch (NonNullViolationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            data = null;
        }

        return new ExecutionResult
        {
            Data = data,
            Errors = context.Errors
        };
    }

    private static async Task<Dictionary<string, object?>> ExecuteFieldsParallelAsync(
        ExecutionContext context,
        ObjectType parentType,
        object? source,
        Dictionary<string, List<FieldNode>> groupedFields,
        IReadOnlyList<object> path)
    {
        List<string> keys = [.. groupedFields.Keys];
        Task<object?>[] tasks = new Task<object?>[keys.Count];
        ExecutionContext[] branches = new ExecutionContext[keys.Count];

        for (int i = 0; i < keys.Count; i++)
        {
            string responseKey = keys[i];
            List<FieldNode> fieldNodes = groupedFields[responseKey];
            IReadOnlyList<object> fieldPath = AppendPath(path, responseKey);
            ExecutionContext branch = context.CreateBranch();
            branches[i] = branch;
            tasks[i] = ExecuteFieldAsync(branch, parentType, source, fieldNodes, fieldPath);
        }

        object?[] completedValues;
        try
        {
            completedValues = await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (NonNullViolationException)
        {
            foreach (ExecutionContext branch in branches)
            {
                context.Errors.AddRange(branch.Errors);
            }

            throw;
        }

        foreach (ExecutionContext branch in branches)
        {
            context.Errors.AddRange(branch.Errors);
        }

        Dictionary<string, object?> result = new(keys.Count, StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            result[keys[i]] = completedValues[i];
        }

        return result;
    }

    private static async Task<Dictionary<string, object?>> ExecuteFieldsSeriallyAsync(
        ExecutionContext context,
        ObjectType parentType,
        object? source,
        Dictionary<string, List<FieldNode>> groupedFields,
        IReadOnlyList<object> path)
    {
        Dictionary<string, object?> result = new(groupedFields.Count, StringComparer.Ordinal);

        foreach ((string responseKey, List<FieldNode> fieldNodes) in groupedFields)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<object> fieldPath = AppendPath(path, responseKey);
            result[responseKey] = await ExecuteFieldAsync(context, parentType, source, fieldNodes, fieldPath)
                .ConfigureAwait(false);
        }

        return result;
    }

    private static async Task<object?> ExecuteFieldAsync(
        ExecutionContext context,
        ObjectType parentType,
        object? source,
        List<FieldNode> fieldNodes,
        IReadOnlyList<object> path)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        FieldNode primaryNode = fieldNodes[0];

        if (!parentType.Fields.TryGetValue(primaryNode.Name, out FieldDefinition? fieldDef))
        {
            context.RecordError($"Field '{primaryNode.Name}' does not exist on type '{parentType.Name}'.",
                primaryNode.Location, path);
            return null;
        }

        bool isNonNull = fieldDef.Type is NonNullType;
        object? resolvedValue;

        try
        {
            Dictionary<string, object?> coercedArgs = BuildArguments(
                fieldDef,
                primaryNode.Arguments,
                context.Variables,
                context.Limits.MaxValueDepth);

            if (fieldDef.Resolver is not null)
            {
                ResolveFieldContext fieldContext = new()
                {
                    Source = source,
                    Arguments = coercedArgs,
                    CancellationToken = context.CancellationToken
                };
                resolvedValue = await fieldDef.Resolver(fieldContext).ConfigureAwait(false);
            }
            else
            {
                resolvedValue = ResolveDefault(source, primaryNode.Name);
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
        {
            context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), primaryNode.Location, path);

            if (isNonNull)
            {
                throw new NonNullViolationException();
            }

            return null;
        }

        CompletedValue completed = await CompleteValueAsync(
            context,
            fieldDef.Type,
            fieldNodes,
            resolvedValue,
            path).ConfigureAwait(false);

        return completed.Value;
    }

    private static async Task<CompletedValue> CompleteValueAsync(
        ExecutionContext context,
        IGraphQLType fieldType,
        List<FieldNode> fieldNodes,
        object? result,
        IReadOnlyList<object> path)
    {
        if (fieldType is NonNullType nonNull)
        {
            if (!TryCheckIsNull(context, result, fieldNodes[0], path, out bool isNull))
            {
                throw new NonNullViolationException();
            }

            if (isNull)
            {
                context.RecordError(
                    $"Cannot return null for non-nullable field '{fieldNodes[0].Name}'.",
                    fieldNodes[0].Location,
                    path);
                throw new NonNullViolationException();
            }

            CompletedValue completed = await CompleteValueAsync(
                context,
                nonNull.InnerType,
                fieldNodes,
                result,
                path).ConfigureAwait(false);

            if (!TryCheckIsNull(context, completed.Value, fieldNodes[0], path, out bool completedIsNull))
            {
                throw new NonNullViolationException();
            }

            if (completedIsNull)
            {
                if (!completed.Failed)
                {
                    context.RecordError(
                        $"Cannot return null for non-nullable field '{fieldNodes[0].Name}'.",
                        fieldNodes[0].Location,
                        path);
                }

                throw new NonNullViolationException();
            }

            return completed;
        }

        if (!TryCheckIsNull(context, result, fieldNodes[0], path, out bool nullableIsNull))
        {
            return CompletedValue.Failure;
        }

        if (nullableIsNull || result is null)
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
                catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
                {
                    context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
                    return CompletedValue.Failure;
                }

            case ListType listType:
                return await CompleteListValueAsync(context, listType, fieldNodes, result, path).ConfigureAwait(false);

            case ObjectType objectType:
                return await CompleteObjectValueAsync(context, objectType, fieldNodes, result, path).ConfigureAwait(false);

            case UnionType unionType:
                ObjectType? resolvedType;
                try
                {
                    resolvedType = unionType.ResolveType(result);
                }
                catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
                {
                    context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
                    return CompletedValue.Failure;
                }

                if (resolvedType is null || !unionType.Contains(resolvedType))
                {
                    context.RecordError(
                        $"Runtime type could not be resolved for union '{unionType.Name}'.",
                        fieldNodes[0].Location,
                        path);
                    return CompletedValue.Failure;
                }

                return await CompleteObjectValueAsync(context, resolvedType, fieldNodes, result, path).ConfigureAwait(false);

            default:
                context.RecordError(
                    $"Unsupported output type '{fieldType.Name}'.",
                    fieldNodes[0].Location,
                    path);
                return CompletedValue.Failure;
        }
    }

    private static async Task<CompletedValue> CompleteListValueAsync(
        ExecutionContext context,
        ListType listType,
        List<FieldNode> fieldNodes,
        object result,
        IReadOnlyList<object> path)
    {
        if (result is JsonElement json)
        {
            JsonElement.ArrayEnumerator jsonEnumerator;
            int jsonLength;
            try
            {
                if (json.ValueKind != JsonValueKind.Array)
                {
                    context.RecordError(
                        $"Expected an enumerable value for list field '{fieldNodes[0].Name}'.",
                        fieldNodes[0].Location,
                        path);
                    return CompletedValue.Failure;
                }

                jsonLength = json.GetArrayLength();
                jsonEnumerator = json.EnumerateArray();
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
            {
                context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
                return CompletedValue.Failure;
            }

            List<object?> jsonItems = new(jsonLength);
            int jsonIndex = 0;
            while (true)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                JsonElement elem;
                try
                {
                    if (!jsonEnumerator.MoveNext())
                    {
                        break;
                    }

                    elem = jsonEnumerator.Current;
                }
                catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
                {
                    context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
                    return CompletedValue.Failure;
                }

                IReadOnlyList<object> itemPath = AppendPath(path, jsonIndex);
                try
                {
                    CompletedValue completedItem = await CompleteValueAsync(
                        context,
                        listType.ElementType,
                        fieldNodes,
                        elem,
                        itemPath).ConfigureAwait(false);
                    jsonItems.Add(completedItem.Value);
                }
                catch (NonNullViolationException)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    return CompletedValue.Failure;
                }

                jsonIndex++;
            }

            return CompletedValue.FromValue(jsonItems);
        }

        if (result is not IEnumerable enumerable
            || result is string
            || result is IDictionary
            || result is IEnumerable<KeyValuePair<string, object?>>)
        {
            context.RecordError(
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
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
        {
            context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
            return CompletedValue.Failure;
        }

        bool disposeFailed = false;
        try
        {
            while (true)
            {
                context.CancellationToken.ThrowIfCancellationRequested();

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
                catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
                {
                    context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
                    return CompletedValue.Failure;
                }

                IReadOnlyList<object> itemPath = AppendPath(path, index);
                try
                {
                    CompletedValue completedItem = await CompleteValueAsync(
                        context,
                        listType.ElementType,
                        fieldNodes,
                        item,
                        itemPath).ConfigureAwait(false);
                    items.Add(completedItem.Value);
                }
                catch (NonNullViolationException)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    return CompletedValue.Failure;
                }

                index++;
            }
        }
        finally
        {
            if (enumerator is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
                {
                    context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
                    disposeFailed = true;
                }
            }
        }

        return disposeFailed ? CompletedValue.Failure : CompletedValue.FromValue(items);
    }

    private static async Task<CompletedValue> CompleteObjectValueAsync(
        ExecutionContext context,
        ObjectType objectType,
        List<FieldNode> fieldNodes,
        object result,
        IReadOnlyList<object> path)
    {
        SelectionSetNode mergedSelectionSet = MergeSelectionSets(fieldNodes);
        Dictionary<string, List<FieldNode>> groupedSubfields;
        try
        {
            groupedSubfields = FieldCollector.CollectFields(
                context.Schema,
                objectType,
                mergedSelectionSet,
                context.Fragments,
                context.Variables,
                new HashSet<string>(StringComparer.Ordinal),
                path.Count,
                context.Limits.MaxExpandedDepth);
        }
        catch (GraphQLRequestException ex)
        {
            context.RecordError(ex.Message, ex.Location ?? fieldNodes[0].Location, path);
            return CompletedValue.Failure;
        }
        catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
        {
            context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), fieldNodes[0].Location, path);
            return CompletedValue.Failure;
        }

        try
        {
            Dictionary<string, object?> obj = await ExecuteFieldsParallelAsync(
                context,
                objectType,
                result,
                groupedSubfields,
                path).ConfigureAwait(false);
            return CompletedValue.FromValue(obj);
        }
        catch (NonNullViolationException)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            return CompletedValue.Failure;
        }
    }

    private static SelectionSetNode MergeSelectionSets(List<FieldNode> fieldNodes)
    {
        if (fieldNodes.Count == 1 && fieldNodes[0].SelectionSet is { } singleSelectionSet)
        {
            return singleSelectionSet;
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
        CoercedVariables variables,
        int maxValueDepth)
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
                out object? coercedValue,
                maxValueDepth))
            {
                provided.Add(argNode.Name);
                result[argNode.Name] = coercedValue;
            }
        }

        foreach ((string name, ArgumentDefinition argDef) in fieldDef.Arguments)
        {
            if (!provided.Contains(name) && argDef.HasDefaultValue)
            {
                result[name] = ValueCoercer.CoerceRuntimeValue(argDef.Type, argDef.DefaultValue, name, maxValueDepth);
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

        if (source is JsonElement { ValueKind: JsonValueKind.Object } jsonObj)
        {
            return jsonObj.TryGetProperty(fieldName, out JsonElement prop) ? prop : null;
        }

        return null;
    }

    private static bool TryCheckIsNull(
        ExecutionContext context,
        object? value,
        FieldNode primaryNode,
        IReadOnlyList<object> path,
        out bool isNull)
    {
        try
        {
            isNull = ValueCoercer.IsNull(value);
            return true;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
        {
            context.RecordError(ExecutionErrorHelper.NormalizeErrorMessage(ex), primaryNode.Location, path);
            isNull = false;
            return false;
        }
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
}
