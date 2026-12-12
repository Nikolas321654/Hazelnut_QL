using System.Globalization;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.TypeSystem;

public class ScalarType : IInputType, IOutputType
{
    private readonly Func<object, object?> _parseValue;
    private readonly Func<object, object?> _serialize;
    private readonly Func<ValueNode, object?>? _parseLiteral;

    /// <summary>
    /// Initializes a new custom scalar type using <paramref name="parseValue"/> for both variable and literal coercion.
    /// </summary>
    /// <param name="name">The GraphQL scalar type name.</param>
    /// <param name="parseValue">
    /// Coerces a non-null external variable value into its internal representation.
    /// Throwing any non-fatal exception (such as <see cref="FormatException"/>, <see cref="ArgumentException"/>, or <see cref="OverflowException"/>)
    /// records a GraphQL request error.
    /// </param>
    /// <param name="serialize">
    /// Coerces a non-null internal value into its serialized output representation.
    /// Throwing any non-fatal exception (including timeouts when the request is not cancelled) records a field execution error.
    /// </param>
    public ScalarType(string name, Func<object, object?> parseValue, Func<object, object?> serialize)
        : this(name, parseValue, serialize, parseLiteral: null)
    {
    }

    /// <summary>
    /// Initializes a new custom scalar type with distinct variable and AST literal parsers.
    /// </summary>
    /// <param name="name">The GraphQL scalar type name.</param>
    /// <param name="parseValue">
    /// Coerces a non-null external variable value into its internal representation.
    /// Any non-fatal exception thrown is reported as a GraphQL request error.
    /// </param>
    /// <param name="serialize">
    /// Coerces a non-null internal value into its serialized output representation.
    /// Any non-fatal exception thrown (when the request is not cancelled) is reported as a field execution error.
    /// </param>
    /// <param name="parseLiteral">
    /// Optional parser for non-null AST literal nodes. Any non-fatal exception thrown is reported as a validation/request error.
    /// </param>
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

    bool IInputType.IsInternalInputType => true;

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
