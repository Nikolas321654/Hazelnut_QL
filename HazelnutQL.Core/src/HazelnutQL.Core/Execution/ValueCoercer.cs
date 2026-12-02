using System.Collections;
using System.Globalization;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Execution;

internal static class ValueCoercer
{
    public static IGraphQLType? ResolveTypeNode(Schema.Schema schema, TypeNode typeNode)
    {
        return typeNode switch
        {
            NamedTypeNode named => schema.GetType(named.Name),
            ListTypeNode list => ResolveTypeNode(schema, list.ElementType) is { } elem
                ? new ListType(elem)
                : null,
            NonNullTypeNode nonNull => ResolveTypeNode(schema, nonNull.InnerType) is { } inner && inner is not NonNullType
                ? new NonNullType(inner)
                : null,
            _ => null
        };
    }

    public static object? CoerceRuntimeValue(IGraphQLType targetType, object? rawValue, string contextName)
    {
        if (targetType is NonNullType nonNull)
        {
            if (IsNull(rawValue))
            {
                throw new FormatException($"Expected non-null value for '{contextName}' of type '{targetType.Name}'.");
            }

            return CoerceRuntimeValue(nonNull.InnerType, rawValue, contextName);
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
                return CoerceList(list.ElementType, rawValue!, contextName);

            default:
                throw new FormatException($"Type '{targetType.Name}' cannot be used as an input type for '{contextName}'.");
        }
    }

    public static object? EvaluateAstValue(
        ValueNode valueNode,
        IGraphQLType? expectedType,
        IReadOnlyDictionary<string, object?> variables,
        string contextName)
    {
        if (valueNode is VariableNode varNode)
        {
            variables.TryGetValue(varNode.Name, out var varValue);
            return expectedType is not null
                ? CoerceRuntimeValue(expectedType, varValue, contextName)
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

        var effectiveType = expectedType is NonNullType nn ? nn.InnerType : expectedType;

        if (effectiveType is ListType listType)
        {
            if (valueNode is ListValueNode listNode)
            {
                var items = new List<object?>(listNode.Values.Count);
                foreach (var item in listNode.Values)
                {
                    items.Add(EvaluateAstValue(item, listType.ElementType, variables, contextName));
                }

                return items;
            }

            // GraphQL spec: a single value can be coerced into a single-element list.
            return new List<object?> { EvaluateAstValue(valueNode, listType.ElementType, variables, contextName) };
        }

        var raw = ExtractLiteral(valueNode);
        if (effectiveType is ScalarType scalar)
        {
            return scalar.ParseValue(raw);
        }

        return raw;
    }

    private static List<object?> CoerceList(IGraphQLType elementType, object rawValue, string contextName)
    {
        if (rawValue is JsonElement json)
        {
            if (json.ValueKind == JsonValueKind.Array)
            {
                var result = new List<object?>(json.GetArrayLength());
                foreach (var elem in json.EnumerateArray())
                {
                    result.Add(CoerceRuntimeValue(elementType, elem, contextName));
                }

                return result;
            }

            return [CoerceRuntimeValue(elementType, json, contextName)];
        }

        if (rawValue is IEnumerable enumerable and not string and not IDictionary)
        {
            var result = new List<object?>();
            foreach (var elem in enumerable)
            {
                result.Add(CoerceRuntimeValue(elementType, elem, contextName));
            }

            return result;
        }

        return [CoerceRuntimeValue(elementType, rawValue, contextName)];
    }

    private static object? ExtractLiteral(ValueNode node)
    {
        return node switch
        {
            IntValueNode i => long.Parse(i.Value, CultureInfo.InvariantCulture),
            FloatValueNode f => ParseFloatLiteral(f.Value),
            StringValueNode s => s.Value,
            BooleanValueNode b => b.Value,
            EnumValueNode e => e.Value,
            NullValueNode => null,
            ListValueNode list => list.Values.Select(ExtractLiteral).ToList(),
            ObjectValueNode obj => obj.Fields.ToDictionary(f => f.Name, f => ExtractLiteral(f.Value), StringComparer.Ordinal),
            _ => throw new FormatException($"Unsupported AST value node '{node.GetType().Name}'.")
        };
    }

    private static double ParseFloatLiteral(string lexeme)
    {
        double value = double.Parse(lexeme, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!double.IsFinite(value))
        {
            throw new FormatException($"Float value '{lexeme}' is out of range.");
        }

        return value;
    }

    private static bool IsNull(object? value) =>
        value is null or JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };
}
