using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.TypeSystem;

namespace HazelnutQL.Core.Tests.TypeSystem;

public class ScalarCoercionTests
{
    private static JsonElement ParseJson(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    [Fact]
    public void ScalarTypes_All_ContainsExpectedBuiltInsInOrder()
    {
        Assert.Equal(5, ScalarTypes.All.Count);
        Assert.Same(ScalarTypes.Int, ScalarTypes.All[0]);
        Assert.Same(ScalarTypes.Float, ScalarTypes.All[1]);
        Assert.Same(ScalarTypes.String, ScalarTypes.All[2]);
        Assert.Same(ScalarTypes.Boolean, ScalarTypes.All[3]);
        Assert.Same(ScalarTypes.ID, ScalarTypes.All[4]);
        Assert.Equal("Int", ScalarTypes.Int.ToString());
        Assert.Equal("Float", ScalarTypes.Float.ToString());
        Assert.Equal("String", ScalarTypes.String.ToString());
        Assert.Equal("Boolean", ScalarTypes.Boolean.ToString());
        Assert.Equal("ID", ScalarTypes.ID.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ScalarType_InvalidName_ThrowsArgumentException(string? invalidName)
    {
        ArgumentException ex = Assert.ThrowsAny<ArgumentException>(() => new ScalarType(invalidName!, v => v, v => v));
        Assert.Equal("name", ex.ParamName);
    }

    [Fact]
    public void ScalarType_NullDelegates_ThrowArgumentNullException()
    {
        ArgumentNullException parseEx = Assert.Throws<ArgumentNullException>(() => new ScalarType("Custom", null!, v => v));
        Assert.Equal("parseValue", parseEx.ParamName);

        ArgumentNullException serializeEx = Assert.Throws<ArgumentNullException>(() => new ScalarType("Custom", v => v, null!));
        Assert.Equal("serialize", serializeEx.ParamName);
    }

    [Fact]
    public void ScalarType_NullAndJsonNullOrUndefined_ShortCircuitBeforeDelegates()
    {
        int parseCalls = 0;
        int serializeCalls = 0;
        int literalCalls = 0;
        ScalarType custom = new(
            "Custom",
            v =>
            {
                parseCalls++;
                return v;
            },
            v =>
            {
                serializeCalls++;
                return v;
            },
            lit =>
            {
                literalCalls++;
                return lit;
            });

        JsonElement jsonNull = ParseJson("null");
        JsonElement jsonUndefined = default;

        Assert.Null(custom.ParseValue(null));
        Assert.Null(custom.ParseValue(jsonNull));
        Assert.Null(custom.ParseValue(jsonUndefined));
        Assert.Null(custom.Serialize(null));
        Assert.Null(custom.Serialize(jsonNull));
        Assert.Null(custom.Serialize(jsonUndefined));
        Assert.Null(custom.ParseLiteral(new NullValueNode()));

        Assert.Equal(0, parseCalls);
        Assert.Equal(0, serializeCalls);
        Assert.Equal(0, literalCalls);
    }

    [Fact]
    public void ScalarType_ParseLiteralNullArgument_ThrowsArgumentNullException()
    {
        ScalarType custom = new("Custom", v => v, v => v);

        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => custom.ParseLiteral(null!));
        Assert.Equal("literal", ex.ParamName);
    }

    [Fact]
    public void ScalarType_CustomParseLiteralDelegate_IsUsedWhenProvided()
    {
        ScalarType upper = new(
            "Upper",
            v => v.ToString()!.ToUpperInvariant(),
            v => v,
            lit => lit is StringValueNode s
                ? s.Value.ToUpperInvariant()
                : throw new FormatException("Expected string literal."));

        Assert.Equal("HELLO", upper.ParseLiteral(new StringValueNode { Value = "hello" }));
        Assert.Throws<FormatException>(() => upper.ParseLiteral(new IntValueNode { Value = "1" }));
    }

    [Fact]
    public void ScalarType_FallbackParseLiteral_ForwardsDecodedPrimitivesToParseValue()
    {
        object? captured = null;
        ScalarType custom = new("Custom", v =>
        {
            captured = v;
            return v;
        }, v => v);

        Assert.Equal("abc", custom.ParseLiteral(new StringValueNode { Value = "abc" }));
        Assert.IsType<string>(captured);

        Assert.Equal(true, custom.ParseLiteral(new BooleanValueNode { Value = true }));
        Assert.IsType<bool>(captured);

        Assert.Equal(42L, custom.ParseLiteral(new IntValueNode { Value = "42" }));
        Assert.IsType<long>(captured);

        Assert.Equal(-9000000000000L, custom.ParseLiteral(new IntValueNode { Value = "-9000000000000" }));
        Assert.IsType<long>(captured);

        object? hugeInt = custom.ParseLiteral(new IntValueNode { Value = "99999999999999999999" });
        Assert.IsType<double>(hugeInt);

        object? finiteFloat = custom.ParseLiteral(new FloatValueNode { Value = "-12.5e2" });
        Assert.Equal(-1250.0, Assert.IsType<double>(finiteFloat));
    }

    [Fact]
    public void ScalarType_FallbackParseLiteral_RejectsOutOfRangeNumbersAndUnsupportedLiterals()
    {
        ScalarType custom = new("Custom", v => v, v => v);
        string hugeOverflow = "1" + new string('0', 400);

        FormatException intOverflowEx = Assert.Throws<FormatException>(() =>
            custom.ParseLiteral(new IntValueNode { Value = hugeOverflow }));
        Assert.Contains("is out of range", intOverflowEx.Message, StringComparison.Ordinal);

        FormatException floatOverflowEx = Assert.Throws<FormatException>(() =>
            custom.ParseLiteral(new FloatValueNode { Value = "1e400" }));
        Assert.Contains("Float value '1e400' is out of range.", floatOverflowEx.Message, StringComparison.Ordinal);

        FormatException negOverflowEx = Assert.Throws<FormatException>(() =>
            custom.ParseLiteral(new FloatValueNode { Value = "-1e400" }));
        Assert.Contains("Float value '-1e400' is out of range.", negOverflowEx.Message, StringComparison.Ordinal);

        foreach (ValueNode unsupported in new ValueNode[]
        {
            new EnumValueNode { Value = "ACTIVE" },
            new ListValueNode(),
            new ObjectValueNode(),
            new VariableNode { Name = "x" }
        })
        {
            FormatException ex = Assert.Throws<FormatException>(() => custom.ParseLiteral(unsupported));
            Assert.Contains($"Scalar 'Custom' cannot represent literal '{unsupported.GetType().Name}'.", ex.Message, StringComparison.Ordinal);
        }
    }

    public static TheoryData<object, int> ValidIntValues() => new()
    {
        { int.MinValue, int.MinValue },
        { 0, 0 },
        { int.MaxValue, int.MaxValue },
        { (long)int.MinValue, int.MinValue },
        { (long)int.MaxValue, int.MaxValue },
        { short.MinValue, short.MinValue },
        { short.MaxValue, short.MaxValue },
        { sbyte.MinValue, sbyte.MinValue },
        { sbyte.MaxValue, sbyte.MaxValue },
        { byte.MinValue, 0 },
        { byte.MaxValue, byte.MaxValue },
        { ushort.MinValue, 0 },
        { ushort.MaxValue, ushort.MaxValue },
        { 0u, 0 },
        { (uint)int.MaxValue, int.MaxValue },
        { 0UL, 0 },
        { (ulong)int.MaxValue, int.MaxValue },
        { -42.0f, -42 },
        { 1000.0f, 1000 },
        { (double)int.MinValue, int.MinValue },
        { 0.0, 0 },
        { (double)int.MaxValue, int.MaxValue },
        { (decimal)int.MinValue, int.MinValue },
        { 0m, 0 },
        { (decimal)int.MaxValue, int.MaxValue },
        { ParseJson("123"), 123 },
        { ParseJson("-2147483648"), int.MinValue }
    };

    [Theory]
    [MemberData(nameof(ValidIntValues))]
    public void Int_ParseValueAndSerialize_AcceptExactIntegral32BitValues(object input, int expected)
    {
        Assert.Equal(expected, ScalarTypes.Int.ParseValue(input));
        Assert.Equal(expected, ScalarTypes.Int.Serialize(input));
    }

    public static TheoryData<object> InvalidIntValues() => new()
    {
        { (long)int.MinValue - 1 },
        { (long)int.MaxValue + 1 },
        { (uint)int.MaxValue + 1u },
        { (ulong)int.MaxValue + 1UL },
        { 1.5f },
        { float.NaN },
        { float.PositiveInfinity },
        { float.NegativeInfinity },
        { 1e20f },
        { 2.5 },
        { -0.1 },
        { double.NaN },
        { double.PositiveInfinity },
        { double.NegativeInfinity },
        { (double)int.MaxValue + 1.0 },
        { (double)int.MinValue - 1.0 },
        { 1.5m },
        { (decimal)int.MaxValue + 1m },
        { (decimal)int.MinValue - 1m },
        { "1" },
        { true },
        { ParseJson("1.5") },
        { ParseJson("\"1\"") },
        { ParseJson("true") },
        { ParseJson("false") },
        { ParseJson("[1]") },
        { ParseJson("{}") }
    };

    [Theory]
    [MemberData(nameof(InvalidIntValues))]
    public void Int_ParseValueAndSerialize_RejectNonIntegralOutOfRangeAndUnsupportedValues(object input)
    {
        Assert.Throws<FormatException>(() => ScalarTypes.Int.ParseValue(input));
        Assert.Throws<FormatException>(() => ScalarTypes.Int.Serialize(input));
    }

    [Theory]
    [InlineData("-2147483648", int.MinValue)]
    [InlineData("0", 0)]
    [InlineData("2147483647", int.MaxValue)]
    public void Int_ParseLiteral_AcceptsInRangeIntValueNodes(string lexeme, int expected)
    {
        Assert.Equal(expected, ScalarTypes.Int.ParseLiteral(new IntValueNode { Value = lexeme }));
    }

    [Fact]
    public void Int_ParseLiteral_RejectsOverflowAndNonIntLiterals()
    {
        Assert.Null(ScalarTypes.Int.ParseLiteral(new NullValueNode()));
        Assert.Throws<FormatException>(() => ScalarTypes.Int.ParseLiteral(new IntValueNode { Value = "2147483648" }));
        Assert.Throws<FormatException>(() => ScalarTypes.Int.ParseLiteral(new IntValueNode { Value = "-2147483649" }));
        Assert.Throws<FormatException>(() => ScalarTypes.Int.ParseLiteral(new FloatValueNode { Value = "1.0" }));
        Assert.Throws<FormatException>(() => ScalarTypes.Int.ParseLiteral(new StringValueNode { Value = "1" }));
        Assert.Throws<FormatException>(() => ScalarTypes.Int.ParseLiteral(new BooleanValueNode { Value = true }));
    }

    public static TheoryData<object, double> ValidFloatValues() => new()
    {
        { -3.25, -3.25 },
        { 1.5f, 1.5 },
        { 2, 2.0 },
        { 9000000000L, 9000000000.0 },
        { (short)-12, -12.0 },
        { (sbyte)-5, -5.0 },
        { (byte)200, 200.0 },
        { (ushort)500, 500.0 },
        { 42u, 42.0 },
        { 42UL, 42.0 },
        { 12.5m, 12.5 },
        { ParseJson("7"), 7.0 },
        { ParseJson("1.5"), 1.5 },
        { ParseJson("1e30"), 1e30 }
    };

    [Theory]
    [MemberData(nameof(ValidFloatValues))]
    public void Float_ParseValueAndSerialize_AcceptFiniteNumbers(object input, double expected)
    {
        Assert.Equal(expected, ScalarTypes.Float.ParseValue(input));
        Assert.Equal(expected, ScalarTypes.Float.Serialize(input));
    }

    public static TheoryData<object> InvalidFloatValues() => new()
    {
        { double.NaN },
        { double.PositiveInfinity },
        { double.NegativeInfinity },
        { float.NaN },
        { float.PositiveInfinity },
        { float.NegativeInfinity },
        { "1.5" },
        { true },
        { ParseJson("\"1.5\"") },
        { ParseJson("true") },
        { ParseJson("[1.5]") }
    };

    [Theory]
    [MemberData(nameof(InvalidFloatValues))]
    public void Float_ParseValueAndSerialize_RejectNonFiniteAndNonNumericValues(object input)
    {
        Assert.Throws<FormatException>(() => ScalarTypes.Float.ParseValue(input));
        Assert.Throws<FormatException>(() => ScalarTypes.Float.Serialize(input));
    }

    [Fact]
    public void Float_ParseLiteral_AcceptsFloatAndIntLiteralsAndRejectsOverflowOrOtherKinds()
    {
        Assert.Null(ScalarTypes.Float.ParseLiteral(new NullValueNode()));
        Assert.Equal(-3.25, ScalarTypes.Float.ParseLiteral(new FloatValueNode { Value = "-3.25" }));
        Assert.Equal(42.0, ScalarTypes.Float.ParseLiteral(new IntValueNode { Value = "42" }));

        Assert.Throws<FormatException>(() => ScalarTypes.Float.ParseLiteral(new FloatValueNode { Value = "1e400" }));
        Assert.Throws<FormatException>(() => ScalarTypes.Float.ParseLiteral(new IntValueNode { Value = "1" + new string('0', 400) }));
        Assert.Throws<FormatException>(() => ScalarTypes.Float.ParseLiteral(new StringValueNode { Value = "1.5" }));
        Assert.Throws<FormatException>(() => ScalarTypes.Float.ParseLiteral(new BooleanValueNode { Value = true }));
        Assert.Throws<FormatException>(() => ScalarTypes.Float.ParseLiteral(new EnumValueNode { Value = "NaN" }));
    }

    [Fact]
    public void String_ParseValue_AcceptsOnlyStringsAndRejectsOtherTypes()
    {
        Assert.Equal(string.Empty, ScalarTypes.String.ParseValue(string.Empty));
        Assert.Equal("abc", ScalarTypes.String.ParseValue("abc"));
        Assert.Equal("json", ScalarTypes.String.ParseValue(ParseJson("\"json\"")));

        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseValue(1));
        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseValue(true));
        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseValue(1.5));
        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseValue(ParseJson("123")));
        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseValue(ParseJson("false")));
    }

    public static TheoryData<object, string> ValidStringSerializeValues() => new()
    {
        { "abc", "abc" },
        { true, "true" },
        { false, "false" },
        { -42, "-42" },
        { 9000000000L, "9000000000" },
        { (short)-7, "-7" },
        { (sbyte)-3, "-3" },
        { (byte)255, "255" },
        { (ushort)65000, "65000" },
        { 123u, "123" },
        { 123UL, "123" },
        { 1.5f, "1.5" },
        { -2.25, "-2.25" },
        { 12.34m, "12.34" },
        { ParseJson("\"hello\""), "hello" },
        { ParseJson("42"), "42" },
        { ParseJson("true"), "true" },
        { ParseJson("false"), "false" }
    };

    [Theory]
    [MemberData(nameof(ValidStringSerializeValues))]
    public void String_Serialize_ConvertsStringsBooleansAndFiniteNumbersLosslessly(object input, string expected)
    {
        Assert.Equal(expected, ScalarTypes.String.Serialize(input));
    }

    public static TheoryData<object> InvalidStringSerializeValues() => new()
    {
        { float.NaN },
        { float.PositiveInfinity },
        { float.NegativeInfinity },
        { double.NaN },
        { double.PositiveInfinity },
        { double.NegativeInfinity },
        { new object() },
        { ParseJson("[1]") },
        { ParseJson("{}") }
    };

    [Theory]
    [MemberData(nameof(InvalidStringSerializeValues))]
    public void String_Serialize_RejectsNonFiniteNumbersAndUnsupportedObjects(object input)
    {
        Assert.Throws<FormatException>(() => ScalarTypes.String.Serialize(input));
    }

    [Fact]
    public void String_ParseLiteral_AcceptsOnlyStringAndNullLiterals()
    {
        Assert.Null(ScalarTypes.String.ParseLiteral(new NullValueNode()));
        Assert.Equal("hello", ScalarTypes.String.ParseLiteral(new StringValueNode { Value = "hello" }));

        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseLiteral(new IntValueNode { Value = "1" }));
        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseLiteral(new BooleanValueNode { Value = true }));
        Assert.Throws<FormatException>(() => ScalarTypes.String.ParseLiteral(new FloatValueNode { Value = "1.5" }));
    }

    [Fact]
    public void Boolean_ParseValueAndSerialize_AcceptOnlyBooleans()
    {
        Assert.Equal(true, ScalarTypes.Boolean.ParseValue(true));
        Assert.Equal(false, ScalarTypes.Boolean.ParseValue(false));
        Assert.Equal(true, ScalarTypes.Boolean.ParseValue(ParseJson("true")));
        Assert.Equal(false, ScalarTypes.Boolean.ParseValue(ParseJson("false")));

        Assert.Equal(true, ScalarTypes.Boolean.Serialize(true));
        Assert.Equal(false, ScalarTypes.Boolean.Serialize(false));
        Assert.Equal(true, ScalarTypes.Boolean.Serialize(ParseJson("true")));
        Assert.Equal(false, ScalarTypes.Boolean.Serialize(ParseJson("false")));

        foreach (object invalid in new object[] { "true", "false", 1, 0, ParseJson("1"), ParseJson("\"true\"") })
        {
            Assert.Throws<FormatException>(() => ScalarTypes.Boolean.ParseValue(invalid));
            Assert.Throws<FormatException>(() => ScalarTypes.Boolean.Serialize(invalid));
        }
    }

    [Fact]
    public void Boolean_ParseLiteral_AcceptsOnlyBooleanAndNullLiterals()
    {
        Assert.Null(ScalarTypes.Boolean.ParseLiteral(new NullValueNode()));
        Assert.Equal(true, ScalarTypes.Boolean.ParseLiteral(new BooleanValueNode { Value = true }));
        Assert.Equal(false, ScalarTypes.Boolean.ParseLiteral(new BooleanValueNode { Value = false }));

        Assert.Throws<FormatException>(() => ScalarTypes.Boolean.ParseLiteral(new StringValueNode { Value = "true" }));
        Assert.Throws<FormatException>(() => ScalarTypes.Boolean.ParseLiteral(new IntValueNode { Value = "1" }));
    }

    [Fact]
    public void Id_ParseValue_AcceptsStringIntAndLongAndRejectsOtherTypes()
    {
        Assert.Equal("abc", ScalarTypes.ID.ParseValue("abc"));
        Assert.Equal("7", ScalarTypes.ID.ParseValue(7));
        Assert.Equal("9000000000", ScalarTypes.ID.ParseValue(9000000000L));
        Assert.Equal("json-id", ScalarTypes.ID.ParseValue(ParseJson("\"json-id\"")));
        Assert.Equal("123", ScalarTypes.ID.ParseValue(ParseJson("123")));

        foreach (object invalid in new object[] { (short)1, (byte)1, 1u, 1.5, true, Guid.Empty, ParseJson("1.5"), ParseJson("true") })
        {
            Assert.Throws<FormatException>(() => ScalarTypes.ID.ParseValue(invalid));
        }
    }

    public static TheoryData<object, string> ValidIdSerializeValues() => new()
    {
        { "x", "x" },
        { 7, "7" },
        { 9000000000L, "9000000000" },
        { (short)-2, "-2" },
        { (sbyte)-1, "-1" },
        { (byte)9, "9" },
        { (ushort)12, "12" },
        { 15u, "15" },
        { 16UL, "16" },
        { new Guid("01020304-0506-0708-090a-0b0c0d0e0f10"), "01020304-0506-0708-090a-0b0c0d0e0f10" },
        { ParseJson("\"id-1\""), "id-1" },
        { ParseJson("99"), "99" }
    };

    [Theory]
    [MemberData(nameof(ValidIdSerializeValues))]
    public void Id_Serialize_AcceptsStringsIntegersAndGuids(object input, string expected)
    {
        Assert.Equal(expected, ScalarTypes.ID.Serialize(input));
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(1.5f)]
    [InlineData(true)]
    public void Id_Serialize_RejectsFloatsAndBooleans(object input)
    {
        Assert.Throws<FormatException>(() => ScalarTypes.ID.Serialize(input));
    }

    [Fact]
    public void Id_Serialize_RejectsDecimalAndJsonFloatOrBoolean()
    {
        Assert.Throws<FormatException>(() => ScalarTypes.ID.Serialize(1.5m));
        Assert.Throws<FormatException>(() => ScalarTypes.ID.Serialize(ParseJson("1.5")));
        Assert.Throws<FormatException>(() => ScalarTypes.ID.Serialize(ParseJson("false")));
    }

    [Fact]
    public void Id_ParseLiteral_AcceptsStringAndIntLiteralsAndRejectsOthers()
    {
        Assert.Null(ScalarTypes.ID.ParseLiteral(new NullValueNode()));
        Assert.Equal("abc", ScalarTypes.ID.ParseLiteral(new StringValueNode { Value = "abc" }));
        Assert.Equal("12345678901234567890", ScalarTypes.ID.ParseLiteral(new IntValueNode { Value = "12345678901234567890" }));

        Assert.Throws<FormatException>(() => ScalarTypes.ID.ParseLiteral(new FloatValueNode { Value = "1.0" }));
        Assert.Throws<FormatException>(() => ScalarTypes.ID.ParseLiteral(new BooleanValueNode { Value = true }));
        Assert.Throws<FormatException>(() => ScalarTypes.ID.ParseLiteral(new EnumValueNode { Value = "ABC" }));
    }
}
