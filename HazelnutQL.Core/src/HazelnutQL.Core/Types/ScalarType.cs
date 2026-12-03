using System.Globalization;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Schema;

public class ScalarType : IInputType, IOutputType
{
    private readonly Func<object, object?> _parseValue;
    private readonly Func<object, object?> _serialize;
    private readonly Func<ValueNode, object?>? _parseLiteral;

    public ScalarType(string name, Func<object, object?> parseValue, Func<object, object?> serialize)
        : this(name, parseValue, serialize, parseLiteral: null)
    {
    }

    public ScalarType(
        string name,
        Func<object, object?> parseValue,
        Func<object, object?> serialize,
        Func<ValueNode, object?>? parseLiteral)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(parseValue);
        ArgumentNullException.ThrowIfNull(serialize);
        Name = name;
        _parseValue = parseValue;
        _serialize = serialize;
        _parseLiteral = parseLiteral;
    }

    public string Name { get; }

    /// <summary>Coerces an external (variable) value to its internal representation.</summary>
    public object? ParseValue(object? value) => value is null || IsJsonNull(value) ? null : _parseValue(value);

    /// <summary>Coerces an AST literal node to its internal representation.</summary>
    public object? ParseLiteral(ValueNode literal)
    {
        ArgumentNullException.ThrowIfNull(literal);
        if (literal is NullValueNode)
        {
            return null;
        }

        if (_parseLiteral is not null)
        {
            return _parseLiteral(literal);
        }

        object raw = literal switch
        {
            StringValueNode s => s.Value,
            BooleanValueNode b => b.Value,
            IntValueNode i => ParseIntFallback(i.Value),
            FloatValueNode f => ParseFiniteDouble(f.Value),
            _ => throw new FormatException($"Scalar '{Name}' cannot represent literal '{literal.GetType().Name}'.")
        };

        return _parseValue(raw);
    }

    /// <summary>Coerces a resolver result to its output representation.</summary>
    public object? Serialize(object? value) => value is null || IsJsonNull(value) ? null : _serialize(value);

    private static object ParseIntFallback(string lexeme)
    {
        if (long.TryParse(lexeme, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l))
        {
            return l;
        }

        return ParseFiniteDouble(lexeme);
    }

    private static double ParseFiniteDouble(string lexeme)
    {
        if (!double.TryParse(lexeme, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value))
        {
            throw new FormatException($"Float value '{lexeme}' is out of range.");
        }

        return value;
    }

    private static bool IsJsonNull(object value) =>
        value is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined };

    public override string ToString() => Name;
}
