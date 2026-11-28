using System.Globalization;
using System.Text.Json;

namespace HazelnutQL.Core.Schema;

public static class ScalarTypes
{
    public static readonly ScalarType Int = new("Int", ParseIntInput, SerializeIntOutput);
    public static readonly ScalarType Float = new("Float", ParseFloatInput, SerializeFloatOutput);
    public static readonly ScalarType String = new("String", ParseStringInput, SerializeStringOutput);
    public static readonly ScalarType Boolean = new("Boolean", ParseBooleanInput, SerializeBooleanOutput);
    public static readonly ScalarType ID = new("ID", ParseIdInput, SerializeIdOutput);

    public static IReadOnlyList<ScalarType> All { get; } = [Int, Float, String, Boolean, ID];

    private static object Unwrap(object value)
    {
        if (value is not JsonElement e)
        {
            return value;
        }

        return e.ValueKind switch
        {
            JsonValueKind.Number => e.TryGetInt64(out var l) ? (object)l : e.GetDouble(),
            JsonValueKind.String => e.GetString() ?? string.Empty,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new FormatException($"Unsupported JSON value kind '{e.ValueKind}'.")
        };
    }

    private static object? ParseIntInput(object raw) => CoerceInt(Unwrap(raw));

    private static object? SerializeIntOutput(object raw) => CoerceInt(Unwrap(raw));

    private static int CoerceInt(object value)
    {
        return value switch
        {
            int i => i,
            long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
            short s => s,
            byte b => b,
            double d when d == Math.Floor(d) && d is >= int.MinValue and <= int.MaxValue => (int)d,
            _ => throw new FormatException($"Int cannot represent value: {value}")
        };
    }

    private static object? ParseFloatInput(object raw) => CoerceFloat(Unwrap(raw));

    private static object? SerializeFloatOutput(object raw) => CoerceFloat(Unwrap(raw));

    private static double CoerceFloat(object value)
    {
        return value switch
        {
            double d when double.IsFinite(d) => d,
            float f when float.IsFinite(f) => f,
            int i => i,
            long l => l,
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

    private static object? SerializeStringOutput(object raw)
    {
        return Unwrap(raw) switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            double d when double.IsFinite(d) => d.ToString(CultureInfo.InvariantCulture),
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

    private static object? SerializeIdOutput(object raw)
    {
        return Unwrap(raw) switch
        {
            string s => s,
            int i => i.ToString(CultureInfo.InvariantCulture),
            long l => l.ToString(CultureInfo.InvariantCulture),
            Guid g => g.ToString(),
            _ => throw new FormatException($"ID cannot represent value: {raw}")
        };
    }
}