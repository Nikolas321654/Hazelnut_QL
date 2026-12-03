using HazelnutQL.Core.AST;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Tests.Parsing;

public class ParserValueAndDepthTests
{
    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "-0")]
    [InlineData("42", "42")]
    [InlineData("-99", "-99")]
    [InlineData("99999999999999999999999999999", "99999999999999999999999999999")]
    public void Parse_IntLiteral_PreservesSourceLexeme(string literal, string expectedLexeme)
    {
        string source = $"{{ f(x: {literal}) }}";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        IntValueNode value = Assert.IsType<IntValueNode>(Assert.Single(field.Arguments).Value);
        Assert.Equal(expectedLexeme, value.Value);
    }

    [Theory]
    [InlineData("0.0", "0.0")]
    [InlineData("-3.14", "-3.14")]
    [InlineData("1e10", "1e10")]
    [InlineData("-2.5E-4", "-2.5E-4")]
    [InlineData("1e400", "1e400")]
    public void Parse_FloatLiteral_PreservesSourceLexemeWithoutRangeError(string literal, string expectedLexeme)
    {
        string source = $"{{ f(x: {literal}) }}";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        FloatValueNode value = Assert.IsType<FloatValueNode>(Assert.Single(field.Arguments).Value);
        Assert.Equal(expectedLexeme, value.Value);
    }

    [Fact]
    public void Parse_StringAndBlockStringLiterals_StoreDecodedStrings()
    {
        const string source = "{ f(a: \"a\\nb\\u0041\\u{1F600}\", b: \"\"\"\n  hello\n  world\n\"\"\") }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Equal("a\nbA\uD83D\uDE00", Assert.IsType<StringValueNode>(field.Arguments[0].Value).Value);
        Assert.Equal("hello\nworld", Assert.IsType<StringValueNode>(field.Arguments[1].Value).Value);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void Parse_BooleanLiteral_SetsExactBooleanValue(string literal, bool expected)
    {
        string source = $"{{ f(flag: {literal}) }}";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        BooleanValueNode value = Assert.IsType<BooleanValueNode>(Assert.Single(field.Arguments).Value);
        Assert.Equal(expected, value.Value);
    }

    [Fact]
    public void Parse_NullLiteral_ProducesNullValueNode()
    {
        const string source = "{ f(x: null) }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        NullValueNode value = Assert.IsType<NullValueNode>(Assert.Single(field.Arguments).Value);
        Assert.Equal(new SourceLocation(1, 8, 7, 11), value.Location);
    }

    [Theory]
    [InlineData("ACTIVE")]
    [InlineData("NORTH_EAST")]
    [InlineData("query")]
    [InlineData("mutation")]
    [InlineData("fragment")]
    [InlineData("on")]
    public void Parse_EnumLiteral_ProducesEnumValueNode(string enumName)
    {
        string source = $"{{ f(kind: {enumName}) }}";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        EnumValueNode value = Assert.IsType<EnumValueNode>(Assert.Single(field.Arguments).Value);
        Assert.Equal(enumName, value.Value);
    }

    [Fact]
    public void Parse_VariableReferencesInNonConstPositions_ProduceVariableNodes()
    {
        const string source = "query Q($id: Int, $true: Boolean, $null: String) @dir(a: $id) { f(list: [$id, 1], obj: { k: $true, nested: [$null] }) @skip(if: $true) }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal("id", Assert.IsType<VariableNode>(Assert.Single(Assert.Single(op.Directives).Arguments).Value).Name);

        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        ListValueNode listArg = Assert.IsType<ListValueNode>(field.Arguments[0].Value);
        Assert.Equal("id", Assert.IsType<VariableNode>(listArg.Values[0]).Name);
        Assert.Equal("1", Assert.IsType<IntValueNode>(listArg.Values[1]).Value);

        ObjectValueNode objArg = Assert.IsType<ObjectValueNode>(field.Arguments[1].Value);
        Assert.Equal("k", objArg.Fields[0].Name);
        Assert.Equal("true", Assert.IsType<VariableNode>(objArg.Fields[0].Value).Name);
        ListValueNode nestedList = Assert.IsType<ListValueNode>(objArg.Fields[1].Value);
        Assert.Equal("null", Assert.IsType<VariableNode>(Assert.Single(nestedList.Values)).Name);

        Assert.Equal("true", Assert.IsType<VariableNode>(Assert.Single(Assert.Single(field.Directives).Arguments).Value).Name);
    }

    [Fact]
    public void Parse_EmptyAndNestedListValues_BuildsListValueNodesWithSpans()
    {
        const string source = "{ f(empty: [], mixed: [1, -2.5, \"s\", true, false, null, ENUM_V, [], [3], { a: $v }]) }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));

        ListValueNode empty = Assert.IsType<ListValueNode>(field.Arguments[0].Value);
        Assert.Empty(empty.Values);
        Assert.Equal(new SourceLocation(1, 12, 11, 13), empty.Location);

        ListValueNode mixed = Assert.IsType<ListValueNode>(field.Arguments[1].Value);
        Assert.Equal(10, mixed.Values.Count);
        Assert.Equal("1", Assert.IsType<IntValueNode>(mixed.Values[0]).Value);
        Assert.Equal("-2.5", Assert.IsType<FloatValueNode>(mixed.Values[1]).Value);
        Assert.Equal("s", Assert.IsType<StringValueNode>(mixed.Values[2]).Value);
        Assert.True(Assert.IsType<BooleanValueNode>(mixed.Values[3]).Value);
        Assert.False(Assert.IsType<BooleanValueNode>(mixed.Values[4]).Value);
        Assert.IsType<NullValueNode>(mixed.Values[5]);
        Assert.Equal("ENUM_V", Assert.IsType<EnumValueNode>(mixed.Values[6]).Value);
        Assert.Empty(Assert.IsType<ListValueNode>(mixed.Values[7]).Values);
        Assert.Equal("3", Assert.IsType<IntValueNode>(Assert.Single(Assert.IsType<ListValueNode>(mixed.Values[8]).Values)).Value);
        ObjectValueNode innerObj = Assert.IsType<ObjectValueNode>(mixed.Values[9]);
        Assert.Equal("v", Assert.IsType<VariableNode>(Assert.Single(innerObj.Fields).Value).Name);
    }

    [Fact]
    public void Parse_EmptyAndNestedObjectValues_BuildsObjectValueAndFieldNodes()
    {
        const string source = "{ f(empty: {}, nested: { id: 1, meta: { tags: [\"x\"], active: true }, null: false, true: null }) }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));

        ObjectValueNode empty = Assert.IsType<ObjectValueNode>(field.Arguments[0].Value);
        Assert.Empty(empty.Fields);
        Assert.Equal(new SourceLocation(1, 12, 11, 13), empty.Location);

        ObjectValueNode nested = Assert.IsType<ObjectValueNode>(field.Arguments[1].Value);
        Assert.Equal(4, nested.Fields.Count);
        Assert.Equal("id", nested.Fields[0].Name);
        Assert.Equal("1", Assert.IsType<IntValueNode>(nested.Fields[0].Value).Value);
        Assert.Equal(new SourceLocation(1, 26, 25, 30), nested.Fields[0].Location);

        ObjectValueNode meta = Assert.IsType<ObjectValueNode>(nested.Fields[1].Value);
        Assert.Equal(2, meta.Fields.Count);
        Assert.Equal("x", Assert.IsType<StringValueNode>(Assert.Single(Assert.IsType<ListValueNode>(meta.Fields[0].Value).Values)).Value);
        Assert.True(Assert.IsType<BooleanValueNode>(meta.Fields[1].Value).Value);

        Assert.Equal("null", nested.Fields[2].Name);
        Assert.False(Assert.IsType<BooleanValueNode>(nested.Fields[2].Value).Value);

        Assert.Equal("true", nested.Fields[3].Name);
        Assert.IsType<NullValueNode>(nested.Fields[3].Value);
    }

    [Theory]
    [InlineData("query Q($x: Int = $y) { a }", 1, 19, 18)]
    [InlineData("query Q($x: [Int] = [1, $y]) { a }", 1, 25, 24)]
    [InlineData("query Q($x: Input = { a: 1, b: $y }) { a }", 1, 32, 31)]
    [InlineData("query Q($x: Input = [{ a: [[$y]] }]) { a }", 1, 29, 28)]
    [InlineData("query Q($x: Int @dir(a: $y)) { a }", 1, 25, 24)]
    [InlineData("query Q($x: Int @dir(a: [$y])) { a }", 1, 26, 25)]
    [InlineData("query Q($x: Int @dir(a: { k: $y })) { a }", 1, 30, 29)]
    public void Parse_VariableInConstantPosition_ThrowsSyntaxExceptionAtVariable(
        string source,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(
            source,
            "Unexpected variable in a constant value.",
            expectedLine,
            expectedColumn,
            expectedStart);
    }

    [Theory]
    [InlineData(")", "Unexpected ParenR ')'.")]
    [InlineData("}", "Unexpected BraceR '}'.")]
    [InlineData("]", "Unexpected BracketR ']'.")]
    [InlineData(":", "Unexpected Colon ':'.")]
    [InlineData("@", "Unexpected At '@'.")]
    [InlineData("!", "Unexpected Bang '!'.")]
    [InlineData("=", "Unexpected Equals '='.")]
    [InlineData("...", "Unexpected Spread '...'.")]
    [InlineData("&", "Unexpected Ampersand '&'.")]
    [InlineData("|", "Unexpected Pipe '|'.")]
    public void Parse_UnexpectedTokenAsValue_ThrowsSyntaxException(string tokenText, string expectedMessage)
    {
        string source = $"{{ f(a: {tokenText}) }}";

        AstTestAssertions.AssertSyntaxError(source, expectedMessage, 1, 8, 7);
    }

    [Theory]
    [InlineData("{ f(a: $) }", "Expected Name, found ParenR ')'.", 1, 9, 8)]
    [InlineData("{ f(a: [1, 2) }", "Unexpected ParenR ')'.", 1, 13, 12)]
    [InlineData("{ f(a: [1, 2", "Unexpected EndOfFile.", 1, 13, 12)]
    [InlineData("{ f(a: { 1: 2 }) }", "Expected Name, found Int '1'.", 1, 10, 9)]
    [InlineData("{ f(a: { k 2 }) }", "Expected Colon, found Int '2'.", 1, 12, 11)]
    [InlineData("{ f(a: { k: }) }", "Unexpected BraceR '}'.", 1, 13, 12)]
    [InlineData("{ f(a: { k: 1 ) }", "Expected Name, found ParenR ')'.", 1, 15, 14)]
    public void Parse_MalformedCompositeValueOrVariable_ThrowsSyntaxExceptionWithLocation(
        string source,
        string expectedMessage,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(source, expectedMessage, expectedLine, expectedColumn, expectedStart);
    }

    [Fact]
    public void Parse_SelectionSetNesting_RespectsExactMaxDepthBoundary()
    {
        const string source = "{ a { b { c } } }";

        DocumentNode doc = Parser.Parse(source, maxDepth: 3);
        AstTestAssertions.AssertValidDocument(source, doc);

        AstTestAssertions.AssertSyntaxError(source, "Maximum nesting depth of 2 exceeded.", 1, 9, 8, maxDepth: 2);
    }

    [Fact]
    public void Parse_DefaultMaxDepth_Allows64NestedSelectionSetsAndRejects65()
    {
        string atLimit = BuildNestedSelectionQuery(64);
        DocumentNode doc = Parser.Parse(atLimit);
        AstTestAssertions.AssertValidDocument(atLimit, doc);

        string overLimit = BuildNestedSelectionQuery(65);
        AstTestAssertions.AssertSyntaxError(overLimit, "Maximum nesting depth of 64 exceeded.", 1, 193, 192);
    }

    [Fact]
    public void Parse_ListTypeNesting_RespectsExactMaxDepthBoundary()
    {
        const string source = "query Q($x: [[Int]]) { a }";

        DocumentNode doc = Parser.Parse(source, maxDepth: 3);
        AstTestAssertions.AssertValidDocument(source, doc);

        AstTestAssertions.AssertSyntaxError(source, "Maximum nesting depth of 2 exceeded.", 1, 15, 14, maxDepth: 2);
    }

    [Fact]
    public void Parse_ListValueNesting_RespectsExactMaxDepthBoundary()
    {
        const string source = "{ f(a: [[[1]]]) }";

        DocumentNode doc = Parser.Parse(source, maxDepth: 4);
        AstTestAssertions.AssertValidDocument(source, doc);

        AstTestAssertions.AssertSyntaxError(source, "Maximum nesting depth of 3 exceeded.", 1, 10, 9, maxDepth: 3);
    }

    [Fact]
    public void Parse_ObjectValueNesting_RespectsExactMaxDepthBoundary()
    {
        const string source = "{ f(a: { x: { y: { z: 1 } } }) }";

        DocumentNode doc = Parser.Parse(source, maxDepth: 4);
        AstTestAssertions.AssertValidDocument(source, doc);

        AstTestAssertions.AssertSyntaxError(source, "Maximum nesting depth of 3 exceeded.", 1, 18, 17, maxDepth: 3);
    }

    [Theory]
    [InlineData("{ a { x } b { y } c { z } }")]
    [InlineData("query Q($a: [Int], $b: [Int], $c: [Int]) { x }")]
    [InlineData("{ f(a: [1], b: [2], c: [3]) }")]
    [InlineData("{ f(a: { k: 1 }, b: { k: 2 }, c: { k: 3 }) }")]
    public void Parse_SequentialNestedSiblings_DecrementDepthAfterEachNode(string source)
    {
        DocumentNode doc = Parser.Parse(source, maxDepth: 2);

        AstTestAssertions.AssertValidDocument(source, doc);
    }

    [Fact]
    public void Parse_ExtremeNestingAcrossAllRecursiveConstructs_RejectsWithoutStackOverflow()
    {
        const int extremeDepth = 5_000;

        string deepSelections = BuildNestedSelectionQuery(extremeDepth);
        AstTestAssertions.AssertSyntaxError(deepSelections, "Maximum nesting depth of 64 exceeded.", 1, 193, 192);

        string deepListValue = "{ f(a: " + new string('[', extremeDepth) + "1" + new string(']', extremeDepth) + ") }";
        AstTestAssertions.AssertSyntaxError(deepListValue, "Maximum nesting depth of 64 exceeded.", 1, 71, 70);

        string deepObjectValue = "{ f(a: " + string.Concat(Enumerable.Repeat("{ k: ", extremeDepth)) + "1" + string.Concat(Enumerable.Repeat(" }", extremeDepth)) + ") }";
        AstTestAssertions.AssertSyntaxError(deepObjectValue, "Maximum nesting depth of 64 exceeded.", 1, 323, 322);

        string deepListType = "query Q($x: " + new string('[', extremeDepth) + "Int" + new string(']', extremeDepth) + ") { a }";
        AstTestAssertions.AssertSyntaxError(deepListType, "Maximum nesting depth of 64 exceeded.", 1, 77, 76);
    }

    private static string BuildNestedSelectionQuery(int depth)
    {
        return string.Concat(Enumerable.Repeat("{ a", depth)) + " x" + string.Concat(Enumerable.Repeat(" }", depth));
    }
}
