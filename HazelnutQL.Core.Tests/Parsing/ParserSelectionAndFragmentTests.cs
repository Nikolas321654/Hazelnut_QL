using HazelnutQL.Core.AST;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Tests.Parsing;

public class ParserSelectionAndFragmentTests
{
    [Fact]
    public void Parse_LeafFieldWithoutAlias_SetsNameAndResponseKey()
    {
        const string source = "{ id }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Null(field.Alias);
        Assert.Equal("id", field.Name);
        Assert.Equal("id", field.ResponseKey);
        Assert.Empty(field.Arguments);
        Assert.Empty(field.Directives);
        Assert.Null(field.SelectionSet);
        Assert.Equal(new SourceLocation(1, 3, 2, 4), field.Location);
    }

    [Fact]
    public void Parse_AliasedField_SetsAliasNameAndResponseKeyWithoutSwapping()
    {
        const string source = "{ smallPic: profilePic }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode field = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Equal("smallPic", field.Alias);
        Assert.Equal("profilePic", field.Name);
        Assert.Equal("smallPic", field.ResponseKey);
        Assert.Equal(new SourceLocation(1, 3, 2, 22), field.Location);
    }

    [Fact]
    public void Parse_ContextualKeywordsAsAliasesAndFieldNames_AreAccepted()
    {
        const string source = "{ true: false, null: on, query: mutation, fragment: id }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal(4, op.SelectionSet.Selections.Count);

        FieldNode first = Assert.IsType<FieldNode>(op.SelectionSet.Selections[0]);
        Assert.Equal("true", first.Alias);
        Assert.Equal("false", first.Name);

        FieldNode second = Assert.IsType<FieldNode>(op.SelectionSet.Selections[1]);
        Assert.Equal("null", second.Alias);
        Assert.Equal("on", second.Name);

        FieldNode third = Assert.IsType<FieldNode>(op.SelectionSet.Selections[2]);
        Assert.Equal("query", third.Alias);
        Assert.Equal("mutation", third.Name);

        FieldNode fourth = Assert.IsType<FieldNode>(op.SelectionSet.Selections[3]);
        Assert.Equal("fragment", fourth.Alias);
        Assert.Equal("id", fourth.Name);
    }

    [Fact]
    public void Parse_FieldWithArgumentsDirectivesAndNestedSelectionSet_BuildsCompleteNode()
    {
        const string source = "{ hero: character(episode: EMPIRE, limit: 5) @include(if: $withFriends) @tag(name: \"v2\") { id name } }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FieldNode hero = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Equal("hero", hero.Alias);
        Assert.Equal("character", hero.Name);

        Assert.Equal(2, hero.Arguments.Count);
        Assert.Equal("episode", hero.Arguments[0].Name);
        Assert.Equal("EMPIRE", Assert.IsType<EnumValueNode>(hero.Arguments[0].Value).Value);
        Assert.Equal("limit", hero.Arguments[1].Name);
        Assert.Equal("5", Assert.IsType<IntValueNode>(hero.Arguments[1].Value).Value);

        Assert.Equal(2, hero.Directives.Count);
        Assert.Equal("include", hero.Directives[0].Name);
        Assert.Equal("withFriends", Assert.IsType<VariableNode>(Assert.Single(hero.Directives[0].Arguments).Value).Name);
        Assert.Equal("tag", hero.Directives[1].Name);
        Assert.Equal("v2", Assert.IsType<StringValueNode>(Assert.Single(hero.Directives[1].Arguments).Value).Value);

        Assert.NotNull(hero.SelectionSet);
        Assert.Equal(2, hero.SelectionSet.Selections.Count);
        Assert.Equal("id", Assert.IsType<FieldNode>(hero.SelectionSet.Selections[0]).Name);
        Assert.Equal("name", Assert.IsType<FieldNode>(hero.SelectionSet.Selections[1]).Name);
    }

    [Fact]
    public void Parse_FragmentSpreadWithDirectives_BuildsFragmentSpreadNode()
    {
        const string source = "{ ...UserFields @include(if: $show) @custom }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FragmentSpreadNode spread = Assert.IsType<FragmentSpreadNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Equal("UserFields", spread.Name);
        Assert.Equal(2, spread.Directives.Count);
        Assert.Equal("include", spread.Directives[0].Name);
        Assert.Equal("custom", spread.Directives[1].Name);
        Assert.Equal(new SourceLocation(1, 3, 2, 43), spread.Location);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("query")]
    [InlineData("mutation")]
    [InlineData("fragment")]
    public void Parse_FragmentSpreadWithContextualName_IsAccepted(string spreadName)
    {
        string source = $"{{ ...{spreadName} }}";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        FragmentSpreadNode spread = Assert.IsType<FragmentSpreadNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Equal(spreadName, spread.Name);
    }

    [Fact]
    public void Parse_TypedInlineFragmentWithDirectives_BuildsInlineFragmentNode()
    {
        const string source = "{ ... on User @skip(if: $hide) { id email } }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        InlineFragmentNode inline = Assert.IsType<InlineFragmentNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.NotNull(inline.TypeCondition);
        Assert.Equal("User", inline.TypeCondition.Name);
        Assert.Equal(new SourceLocation(1, 10, 9, 13), inline.TypeCondition.Location);
        Assert.Equal("skip", Assert.Single(inline.Directives).Name);
        Assert.Equal(2, inline.SelectionSet.Selections.Count);
    }

    [Fact]
    public void Parse_UntypedInlineFragmentWithoutDirectives_SetsNullTypeCondition()
    {
        const string source = "{ ... { id } }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        InlineFragmentNode inline = Assert.IsType<InlineFragmentNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Null(inline.TypeCondition);
        Assert.Empty(inline.Directives);
        Assert.Equal("id", Assert.IsType<FieldNode>(Assert.Single(inline.SelectionSet.Selections)).Name);
        Assert.Equal(new SourceLocation(1, 3, 2, 12), inline.Location);
    }

    [Fact]
    public void Parse_UntypedInlineFragmentWithDirectives_SetsNullTypeConditionAndPreservesDirectives()
    {
        const string source = "{ ... @include(if: $flag) { id name } }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        InlineFragmentNode inline = Assert.IsType<InlineFragmentNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Null(inline.TypeCondition);
        DirectiveNode directive = Assert.Single(inline.Directives);
        Assert.Equal("include", directive.Name);
        Assert.Equal(2, inline.SelectionSet.Selections.Count);
    }

    [Fact]
    public void Parse_FragmentDefinitionWithDirectives_BuildsCompleteFragmentNode()
    {
        const string source = "fragment UserFields on User @dir(flag: $v) { id name }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        FragmentDefinitionNode fragment = Assert.IsType<FragmentDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal("UserFields", fragment.Name);
        Assert.Equal("User", fragment.TypeCondition.Name);
        Assert.Equal(new SourceLocation(1, 24, 23, 27), fragment.TypeCondition.Location);
        DirectiveNode directive = Assert.Single(fragment.Directives);
        Assert.Equal("dir", directive.Name);
        Assert.Equal("v", Assert.IsType<VariableNode>(Assert.Single(directive.Arguments).Value).Name);
        Assert.Equal(2, fragment.SelectionSet.Selections.Count);
        Assert.Equal(new SourceLocation(1, 1, 0, source.Length), fragment.Location);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("query")]
    [InlineData("mutation")]
    [InlineData("fragment")]
    public void Parse_FragmentDefinitionWithContextualKeywordNameAndTypeCondition_IsAccepted(string keyword)
    {
        string source = $"fragment {keyword} on {keyword} {{ id }}";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        FragmentDefinitionNode fragment = Assert.IsType<FragmentDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal(keyword, fragment.Name);
        Assert.Equal(keyword, fragment.TypeCondition.Name);
    }

    [Theory]
    [InlineData("{}", "Expected Name, found BraceR '}'.", 1, 2, 1)]
    [InlineData("{ a", "Expected Name, found EndOfFile.", 1, 4, 3)]
    [InlineData("{ alias: }", "Expected Name, found BraceR '}'.", 1, 10, 9)]
    [InlineData("{ alias: 123 }", "Expected Name, found Int '123'.", 1, 10, 9)]
    [InlineData("{ f() }", "Expected Name, found ParenR ')'.", 1, 5, 4)]
    [InlineData("{ f(a 1) }", "Expected Colon, found Int '1'.", 1, 7, 6)]
    [InlineData("{ f(a: ) }", "Unexpected ParenR ')'.", 1, 8, 7)]
    [InlineData("{ f(a: 1 }", "Expected Name, found BraceR '}'.", 1, 10, 9)]
    [InlineData("{ a @ }", "Expected Name, found BraceR '}'.", 1, 7, 6)]
    [InlineData("{ a @dir() }", "Expected Name, found ParenR ')'.", 1, 10, 9)]
    public void Parse_MalformedSelectionFieldArgumentOrDirective_ThrowsSyntaxExceptionWithLocation(
        string source,
        string expectedMessage,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(source, expectedMessage, expectedLine, expectedColumn, expectedStart);
    }

    [Theory]
    [InlineData("fragment on on User { id }", "Unexpected Name 'on'.", 1, 10, 9)]
    [InlineData("fragment { id }", "Expected Name, found BraceL '{'.", 1, 10, 9)]
    [InlineData("fragment F { id }", "Expected 'on', found BraceL '{'.", 1, 12, 11)]
    [InlineData("fragment F of User { id }", "Expected 'on', found Name 'of'.", 1, 12, 11)]
    [InlineData("fragment F on [User] { id }", "Expected Name, found BracketL '['.", 1, 15, 14)]
    [InlineData("fragment F on User", "Expected BraceL, found EndOfFile.", 1, 19, 18)]
    [InlineData("{ ... on { id } }", "Expected Name, found BraceL '{'.", 1, 10, 9)]
    [InlineData("{ ... }", "Expected BraceL, found BraceR '}'.", 1, 7, 6)]
    [InlineData("{ ... 123 }", "Expected BraceL, found Int '123'.", 1, 7, 6)]
    public void Parse_MalformedFragmentDefinitionOrInlineFragment_ThrowsSyntaxExceptionWithLocation(
        string source,
        string expectedMessage,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(source, expectedMessage, expectedLine, expectedColumn, expectedStart);
    }
}
