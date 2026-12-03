using System.Collections;
using System.Globalization;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Execution;

internal static class ValueCoercer
{
    private const int MaxValueDepth = 128;

    public static IGraphQLType? ResolveTypeNode(Schema.Schema schema, TypeNode typeNode)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(typeNode);
        return schema.ResolveType(typeNode);
    }

    public static object? CoerceRuntimeValue(IGraphQLType targetType, object? rawValue, string contextName)
    {
        return CoerceRuntimeValueCore(targetType, rawValue, contextName, 0);
    }

    public static object? EvaluateAstValue(
        ValueNode valueNode,
        IGraphQLType? expectedType,
        IReadOnlyDictionary<string, object?> variables,
        string contextName)
    {
        return EvaluateAstValueCore(valueNode, expectedType, variables, contextName, 0);
    }

    public static bool TryEvaluateArgumentValue(
        ValueNode valueNode,
        IGraphQLType expectedType,
        IReadOnlyDictionary<string, object?> variables,
        string contextName,
        out object? coercedValue)
    {
        if (valueNode is VariableNode varNode && !variables.ContainsKey(varNode.Name))
        {
            coercedValue = null;
            return false;
        }

        coercedValue = EvaluateAstValueCore(valueNode, expectedType, variables, contextName, 0);
        return true;
    }

    internal static bool IsNull(object? value) =>
        value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    private static object? CoerceRuntimeValueCore(
        IGraphQLType targetType,
        object? rawValue,
        string contextName,
        int depth)
    {
        if (depth > MaxValueDepth)
        {
            throw new FormatException($"Value for '{contextName}' exceeds maximum nesting depth of {MaxValueDepth}.");
        }

        if (targetType is NonNullType nonNull)
        {
            if (IsNull(rawValue))
            {
                throw new FormatException($"Expected non-null value for '{contextName}' of type '{targetType.Name}'.");
            }

            return CoerceRuntimeValueCore(nonNull.InnerType, rawValue, contextName, depth);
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
                return CoerceList(list.ElementType, rawValue!, contextName, depth);

            default:
                throw new FormatException($"Type '{targetType.Name}' cannot be used as an input type for '{contextName}'.");
        }
    }

    private static object? EvaluateAstValueCore(
        ValueNode valueNode,
        IGraphQLType? expectedType,
        IReadOnlyDictionary<string, object?> variables,
        string contextName,
        int depth)
    {
        if (depth > MaxValueDepth)
        {
            throw new FormatException($"Value for '{contextName}' exceeds maximum nesting depth of {MaxValueDepth}.");
        }

        if (valueNode is VariableNode varNode)
        {
            variables.TryGetValue(varNode.Name, out object? varValue);
            return expectedType is not null
                ? CoerceRuntimeValueCore(expectedType, varValue, contextName, depth + 1)
                : varValue;
        }

        if (valueNode is NullValueNode)
        {
            if (expectedType is NonNullType)
            {
                throw new FormatException($"Expected non-null value for '{contextName}' of type '{expectedType.Name}'.");
            }

            return null;
        }

        IGraphQLType? effectiveType = expectedType is NonNullType nn ? nn.InnerType : expectedType;

        if (effectiveType is ListType listType)
        {
            if (valueNode is ListValueNode listNode)
            {
                List<object?> items = new(listNode.Values.Count);
                foreach (ValueNode item in listNode.Values)
                {
                    items.Add(EvaluateAstValueCore(item, listType.ElementType, variables, contextName, depth + 1));
                }

                return items;
            }

            // GraphQL spec: a single value can be coerced into a single-element list.
            return new List<object?>
            {
                EvaluateAstValueCore(valueNode, listType.ElementType, variables, contextName, depth + 1)
            };
        }

        if (effectiveType is ScalarType scalar)
        {
            return scalar.ParseLiteral(valueNode);
        }

        if (effectiveType is null)
        {
            return ExtractUntypedLiteral(valueNode, depth);
        }

        throw new FormatException($"Type '{effectiveType.Name}' cannot be used as an input type for '{contextName}'.");
    }

    private static List<object?> CoerceList(IGraphQLType elementType, object rawValue, string contextName, int depth)
    {
        if (rawValue is JsonElement json)
        {
            if (json.ValueKind == JsonValueKind.Array)
            {
                List<object?> result = new(json.GetArrayLength());
                foreach (JsonElement elem in json.EnumerateArray())
                {
                    result.Add(CoerceRuntimeValueCore(elementType, elem, contextName, depth + 1));
                }

                return result;
            }

            return [CoerceRuntimeValueCore(elementType, json, contextName, depth + 1)];
        }

        if (rawValue is IEnumerable enumerable
            and not string
            and not IDictionary
            and not IEnumerable<KeyValuePair<string, object?>>)
        {
            List<object?> result = [];
            foreach (object? elem in enumerable)
            {
                result.Add(CoerceRuntimeValueCore(elementType, elem, contextName, depth + 1));
            }

            return result;
        }

        return [CoerceRuntimeValueCore(elementType, rawValue, contextName, depth + 1)];
    }

    private static object? ExtractUntypedLiteral(ValueNode node, int depth)
    {
        if (depth > MaxValueDepth)
        {
            throw new FormatException($"Literal value exceeds maximum nesting depth of {MaxValueDepth}.");
        }

        switch (node)
        {
            case IntValueNode i:
                return long.TryParse(i.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
                    ? parsed
                    : throw new FormatException($"Int value '{i.Value}' is out of range.");

            case FloatValueNode f:
                return ParseFloatLiteral(f.Value);

            case StringValueNode s:
                return s.Value;

            case BooleanValueNode b:
                return b.Value;

            case EnumValueNode e:
                return e.Value;

            case NullValueNode:
                return null;

            case ListValueNode list:
            {
                List<object?> items = new(list.Values.Count);
                foreach (ValueNode item in list.Values)
                {
                    items.Add(ExtractUntypedLiteral(item, depth + 1));
                }

                return items;
            }

            case ObjectValueNode obj:
            {
                Dictionary<string, object?> dict = new(obj.Fields.Count, StringComparer.Ordinal);
                foreach (ObjectFieldNode field in obj.Fields)
                {
                    dict[field.Name] = ExtractUntypedLiteral(field.Value, depth + 1);
                }

                return dict;
            }

            default:
                throw new FormatException($"Unsupported AST value node '{node.GetType().Name}'.");
        }
    }

    private static double ParseFloatLiteral(string lexeme)
    {
        if (!double.TryParse(lexeme, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value))
        {
            throw new FormatException($"Float value '{lexeme}' is out of range.");
        }

        return value;
    }
}
