using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Execution;

internal static class ValueCoercer
{
    public static object? CoerceRuntimeValue(
        IGraphQLType targetType,
        object? rawValue,
        string contextName,
        int maxDepth = ExecutionLimits.DefaultMaxValueDepth)
    {
        return CoerceRuntimeValueCore(targetType, rawValue, contextName, 0, maxDepth);
    }

    public static object? EvaluateAstValue(
        ValueNode valueNode,
        IGraphQLType expectedType,
        CoercedVariables variables,
        string contextName,
        int maxDepth = ExecutionLimits.DefaultMaxValueDepth)
    {
        return EvaluateAstValueCore(valueNode, expectedType, variables, contextName, 0, maxDepth);
    }

    public static bool TryEvaluateArgumentValue(
        ValueNode valueNode,
        IGraphQLType expectedType,
        CoercedVariables variables,
        string contextName,
        out object? coercedValue,
        int maxDepth = ExecutionLimits.DefaultMaxValueDepth)
    {
        if (valueNode is VariableNode varNode && !variables.ContainsKey(varNode.Name))
        {
            coercedValue = null;
            return false;
        }

        coercedValue = EvaluateAstValueCore(valueNode, expectedType, variables, contextName, 0, maxDepth);
        return true;
    }

    internal static bool IsNull([NotNullWhen(false)] object? value) =>
        value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static object? CoerceRuntimeValueCore(
        IGraphQLType targetType,
        object? rawValue,
        string contextName,
        int depth,
        int maxDepth)
    {
        if (depth > maxDepth)
        {
            throw new FormatException($"Value for '{contextName}' exceeds maximum nesting depth of {maxDepth}.");
        }

        if (targetType is NonNullType nonNull)
        {
            if (IsNull(rawValue))
            {
                throw new FormatException($"Expected non-null value for '{contextName}' of type '{targetType.Name}'.");
            }

            return CoerceRuntimeValueCore(nonNull.InnerType, rawValue, contextName, depth, maxDepth);
        }

        if (IsNull(rawValue))
        {
            return null;
        }

        switch (targetType)
        {
            case ScalarType scalar:
                return scalar.ParseValue(rawValue);

            case ListType list:
                return CoerceList(list.ElementType, rawValue, contextName, depth, maxDepth);

            default:
                throw new FormatException($"Type '{targetType.Name}' cannot be used as an input type for '{contextName}'.");
        }
    }

    private static object? EvaluateAstValueCore(
        ValueNode valueNode,
        IGraphQLType expectedType,
        CoercedVariables variables,
        string contextName,
        int depth,
        int maxDepth)
    {
        if (depth > maxDepth)
        {
            throw new FormatException($"Value for '{contextName}' exceeds maximum nesting depth of {maxDepth}.");
        }

        if (valueNode is VariableNode varNode)
        {
            variables.TryGetValue(varNode.Name, out object? varValue);
            return ValidateCoercedValueForLocation(expectedType, varValue, contextName, depth + 1, maxDepth);
        }

        if (valueNode is NullValueNode)
        {
            if (expectedType is NonNullType)
            {
                throw new FormatException($"Expected non-null value for '{contextName}' of type '{expectedType.Name}'.");
            }

            return null;
        }

        IGraphQLType effectiveType = expectedType is NonNullType nn ? nn.InnerType : expectedType;

        if (effectiveType is ListType listType)
        {
            if (valueNode is ListValueNode listNode)
            {
                List<object?> items = new(listNode.Values.Count);
                foreach (ValueNode item in listNode.Values)
                {
                    items.Add(EvaluateAstValueCore(item, listType.ElementType, variables, contextName, depth + 1, maxDepth));
                }

                return items;
            }

            // GraphQL spec: a single value can be coerced into a single-element list.
            return new List<object?>
            {
                EvaluateAstValueCore(valueNode, listType.ElementType, variables, contextName, depth + 1, maxDepth)
            };
        }

        if (effectiveType is ScalarType scalar)
        {
            return scalar.ParseLiteral(valueNode);
        }

        throw new FormatException($"Type '{effectiveType.Name}' cannot be used as an input type for '{contextName}'.");
    }

    private static object? ValidateCoercedValueForLocation(
        IGraphQLType targetType,
        object? coercedValue,
        string contextName,
        int depth,
        int maxDepth)
    {
        if (depth > maxDepth)
        {
            throw new FormatException($"Value for '{contextName}' exceeds maximum nesting depth of {maxDepth}.");
        }

        if (targetType is NonNullType nonNull)
        {
            if (IsNull(coercedValue))
            {
                throw new FormatException($"Expected non-null value for '{contextName}' of type '{targetType.Name}'.");
            }

            return ValidateCoercedValueForLocation(nonNull.InnerType, coercedValue, contextName, depth, maxDepth);
        }

        if (IsNull(coercedValue))
        {
            return null;
        }

        if (targetType is ListType listType && coercedValue is IEnumerable enumerable and not string)
        {
            foreach (object? item in enumerable)
            {
                ValidateCoercedValueForLocation(listType.ElementType, item, contextName, depth + 1, maxDepth);
            }
        }

        return coercedValue;
    }

    private static List<object?> CoerceList(IGraphQLType elementType, object rawValue, string contextName, int depth, int maxDepth)
    {
        if (rawValue is JsonElement json)
        {
            if (json.ValueKind == JsonValueKind.Array)
            {
                List<object?> result = new(json.GetArrayLength());
                foreach (JsonElement elem in json.EnumerateArray())
                {
                    result.Add(CoerceRuntimeValueCore(elementType, elem, contextName, depth + 1, maxDepth));
                }

                return result;
            }

            return [CoerceRuntimeValueCore(elementType, json, contextName, depth + 1, maxDepth)];
        }

        if (rawValue is IEnumerable enumerable
            and not string
            and not IDictionary
            and not IEnumerable<KeyValuePair<string, object?>>)
        {
            List<object?> result = [];
            foreach (object? elem in enumerable)
            {
                result.Add(CoerceRuntimeValueCore(elementType, elem, contextName, depth + 1, maxDepth));
            }

            return result;
        }

        return [CoerceRuntimeValueCore(elementType, rawValue, contextName, depth + 1, maxDepth)];
    }
}
