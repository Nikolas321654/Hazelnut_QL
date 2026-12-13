using System.Globalization;
using System.Text.Json;
using HazelnutQL.Core.AST;

namespace HazelnutQL.Core.TypeSystem;

public static class ScalarTypes
{
    public static readonly ScalarType Int = new("Int", ParseIntInput, SerializeIntOutput, ParseIntLiteral);
    public static readonly ScalarType Float = new("Float", ParseFloatInput, SerializeFloatOutput, ParseFloatLiteral);
    public static readonly ScalarType String = new("String", ParseStringInput, SerializeStringOutput, ParseStringLiteral);
    public static readonly ScalarType Boolean = new("Boolean", ParseBooleanInput, SerializeBooleanOutput, ParseBooleanLiteral);
    public static readonly ScalarType ID = new("ID", ParseIdInput, SerializeIdOutput, ParseIdLiteral);

    public static IReadOnlyList<ScalarType> All { get; } = [Int, Float, String, Boolean, ID];

    private static object Unwrap(object value)
    {
        if (value is not JsonElement e)
        {
            return value;
        }

        return e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetInt64(out long l) ? (object)l : e.GetDouble(),
            JsonValueKind.String => e.GetString() ?? string.Empty,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new FormatException($"Unsupported JSON value kind '{e.ValueKind}'.")
        };
    }

    private static object? ParseIntInput(object raw)
    {
        if (raw is JsonElement { ValueKind: JsonValueKind.Number } je && !je.TryGetInt64(out _))
        {
            throw new FormatException($"Int cannot represent non-integer value: {je.GetRawText()}");
        }

        return CoerceInt(Unwrap(raw));
    }

    private static object? SerializeIntOutput(object raw) => CoerceInt(Unwrap(raw));

    private static object? ParseIntLiteral(ValueNode literal)
    {
        if (literal is IntValueNode intNode)
        {
            if (int.TryParse(intNode.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsed))
            {
                return parsed;
            }

            throw new FormatException($"Int cannot represent non 32-bit signed integer value: {intNode.Value}");
        }

        throw new FormatException($"Int cannot represent non-integer value: {FormatLiteral(literal)}");
    }

    private static int CoerceInt(object value)
    {
        return value switch
        {
            int i => i,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            short s => s,
            sbyte sb => sb,
            byte b => b,
            ushort us => us,
            uint ui when ui <= int.MaxValue => (int)ui,
            ulong ul when ul <= int.MaxValue => (int)ul,
            float f when float.IsFinite(f) && (double)f == Math.Truncate(f) && (double)f is >= int.MinValue and <= int.MaxValue => (int)(double)f,
            double d when double.IsFinite(d) && d == Math.Truncate(d) && d is >= int.MinValue and <= int.MaxValue => (int)d,
            decimal m when decimal.Truncate(m) == m && m is >= int.MinValue and <= int.MaxValue => (int)m,
            _ => throw new FormatException($"Int cannot represent value: {value}")
        };
    }

    private static object? ParseFloatInput(object raw) => CoerceFloat(Unwrap(raw));

    private static object? SerializeFloatOutput(object raw) => CoerceFloat(Unwrap(raw));

    private static object? ParseFloatLiteral(ValueNode literal)
    {
        string? lexeme = literal switch
        {
            FloatValueNode f => f.Value,
            IntValueNode i => i.Value,
            _ => null
        };

        if (lexeme is not null)
        {
            if (double.TryParse(lexeme, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                && double.IsFinite(parsed))
            {
                return parsed;
            }

            throw new FormatException($"Float cannot represent non-finite value: {lexeme}");
        }

        throw new FormatException($"Float cannot represent value: {FormatLiteral(literal)}");
    }

    private static double CoerceFloat(object value)
    {
        return value switch
        {
            double d when double.IsFinite(d) => d,
            float f when float.IsFinite(f) => f,
            int i => i,
            long l => l,
            short s => s,
            sbyte sb => sb,
            byte b => b,
            ushort us => us,
            uint ui => ui,
            ulong ul => ul,
            decimal m when double.IsFinite((double)m) => (double)m,
            _ => throw new FormatException($"Float cannot represent value: {value}")
        };
    }

    private static object? ParseStringInput(object raw)
    {
        return Unwrap(raw) switch
        {
            string s => s,
            _ => throw new FormatException($"String cannot represent value: {raw}")
        };
    }

    private static object? ParseStringLiteral(ValueNode literal)
    {
        if (literal is StringValueNode stringNode)
        {
            return stringNode.Value;
        }

        throw new FormatException($"String cannot represent a non-string value: {literal.GetType().Name}");
    }

    private static object? SerializeStringOutput(object raw)
    {
        return Unwrap(raw) switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            short s => s.ToString(CultureInfo.InvariantCulture),
            sbyte sb => sb.ToString(CultureInfo.InvariantCulture),
            byte b => b.ToString(CultureInfo.InvariantCulture),
            ushort us => us.ToString(CultureInfo.InvariantCulture),
            uint ui => ui.ToString(CultureInfo.InvariantCulture),
            ulong ul => ul.ToString(CultureInfo.InvariantCulture),
            float f when float.IsFinite(f) => f.ToString(CultureInfo.InvariantCulture),
            double d when double.IsFinite(d) => d.ToString(CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            _ => throw new FormatException($"String cannot represent value: {raw}")
        };
    }

    private static object? ParseBooleanInput(object raw)
    {
        return Unwrap(raw) switch
        {
            bool b => b,
            _ => throw new FormatException($"Boolean cannot represent value: {raw}")
        };
    }

    private static object? ParseBooleanLiteral(ValueNode literal)
    {
        if (literal is BooleanValueNode boolNode)
        {
            return boolNode.Value;
        }

        throw new FormatException($"Boolean cannot represent a non-boolean value: {literal.GetType().Name}");
    }

    private static object? SerializeBooleanOutput(object raw)
    {
        return Unwrap(raw) switch
        {
            bool b => b,
            _ => throw new FormatException($"Boolean cannot represent value: {raw}")
        };
    }

    private static object? ParseIdInput(object raw)
    {
        return Unwrap(raw) switch
        {
            string s => s,
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            _ => throw new FormatException($"ID cannot represent value: {raw}")
        };
    }

    private static object? ParseIdLiteral(ValueNode literal)
    {
        return literal switch
        {
            StringValueNode s => s.Value,
            IntValueNode i => i.Value,
            _ => throw new FormatException($"ID cannot represent value: {literal.GetType().Name}")
        };
    }

    private static object? SerializeIdOutput(object raw)
    {
        return Unwrap(raw) switch
        {
            string s => s,
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            short s => s.ToString(CultureInfo.InvariantCulture),
            sbyte sb => sb.ToString(CultureInfo.InvariantCulture),
            byte b => b.ToString(CultureInfo.InvariantCulture),
            ushort us => us.ToString(CultureInfo.InvariantCulture),
            uint ui => ui.ToString(CultureInfo.InvariantCulture),
            ulong ul => ul.ToString(CultureInfo.InvariantCulture),
            Guid g => g.ToString(),
            _ => throw new FormatException($"ID cannot represent value: {raw}")
        };
    }

    private static string FormatLiteral(ValueNode literal) => literal switch
    {
        IntValueNode i => i.Value,
        FloatValueNode f => f.Value,
        StringValueNode s => $"\"{s.Value}\"",
        BooleanValueNode b => b.Value ? "true" : "false",
        NullValueNode => "null",
        EnumValueNode e => e.Value,
        _ => literal.GetType().Name
    };
}
