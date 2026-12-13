using HazelnutQL.Core.AST;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Tests.Parsing;

public class ParserTests
{
    [Fact]
    public void DefaultMaxDepth_Is64()
    {
        Assert.Equal(64, Parser.DefaultMaxDepth);
    }

    [Fact]
    public void ParseDocument_InstanceMethod_MatchesStaticParse()
    {
        const string source = "{ id }";

        DocumentNode staticDoc = Parser.Parse(source);
        DocumentNode instanceDoc = new Parser(source).ParseDocument();

        AstTestAssertions.AssertValidDocument(source, staticDoc);
        AstTestAssertions.AssertValidDocument(source, instanceDoc);
        Assert.Equal(staticDoc.Location, instanceDoc.Location);

        OperationDefinitionNode staticOp = Assert.IsType<OperationDefinitionNode>(Assert.Single(staticDoc.Definitions));
        OperationDefinitionNode instanceOp = Assert.IsType<OperationDefinitionNode>(Assert.Single(instanceDoc.Definitions));
        Assert.Equal(staticOp.Operation, instanceOp.Operation);
        Assert.Equal(staticOp.Location, instanceOp.Location);
        Assert.Equal(
            Assert.IsType<FieldNode>(Assert.Single(staticOp.SelectionSet.Selections)).Name,
            Assert.IsType<FieldNode>(Assert.Single(instanceOp.SelectionSet.Selections)).Name);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Constructor_NonPositiveMaxDepth_ThrowsArgumentOutOfRangeException(int maxDepth)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Parser("{ id }", maxDepth));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parser.Parse("{ id }", maxDepth));
    }

    [Fact]
    public void Constructor_NullSource_ThrowsArgumentNullException()
    {
        Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => new Parser(null!)).ParamName);
        Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => Parser.Parse(null!)).ParamName);
    }

    [Fact]
    public void Parse_ShorthandQuery_BuildsAnonymousQueryWithExactSpans()
    {
        const string source = "{ user(id: 1) { id name: fullName } }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        Assert.Equal(new SourceLocation(1, 1, 0, source.Length), doc.Location);

        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal(OperationType.Query, op.Operation);
        Assert.Null(op.Name);
        Assert.Empty(op.VariableDefinitions);
        Assert.Empty(op.Directives);
        Assert.Equal(doc.Location, op.Location);

        FieldNode userField = Assert.IsType<FieldNode>(Assert.Single(op.SelectionSet.Selections));
        Assert.Equal("user", userField.Name);
        Assert.Null(userField.Alias);
        Assert.Equal("user", userField.ResponseKey);
        ArgumentNode arg = Assert.Single(userField.Arguments);
        Assert.Equal("id", arg.Name);
        Assert.Equal("1", Assert.IsType<IntValueNode>(arg.Value).Value);

        Assert.NotNull(userField.SelectionSet);
        Assert.Equal(2, userField.SelectionSet.Selections.Count);
        FieldNode aliased = Assert.IsType<FieldNode>(userField.SelectionSet.Selections[1]);
        Assert.Equal("name", aliased.Alias);
        Assert.Equal("fullName", aliased.Name);
        Assert.Equal("name", aliased.ResponseKey);
    }

    [Fact]
    public void Parse_LeadingAndTrailingTriviaAndBom_ExcludedFromDocumentSpan()
    {
        const string source = "\uFEFF  # comment\n , { id } , # end\n ";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        int start = source.IndexOf('{');
        int end = source.LastIndexOf('}') + 1;
        Assert.Equal(new SourceLocation(2, 4, start, end), doc.Location);
    }

    [Fact]
    public void Parse_AnonymousQueryAndMutation_SetsOperationTypeWithNullName()
    {
        const string source = "query { a } mutation { b }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        Assert.Equal(2, doc.Definitions.Count);

        OperationDefinitionNode queryOp = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);
        Assert.Equal(OperationType.Query, queryOp.Operation);
        Assert.Null(queryOp.Name);

        OperationDefinitionNode mutationOp = Assert.IsType<OperationDefinitionNode>(doc.Definitions[1]);
        Assert.Equal(OperationType.Mutation, mutationOp.Operation);
        Assert.Null(mutationOp.Name);
    }

    [Fact]
    public void Parse_MultiDefinitionDocument_PreservesDefinitionOrder()
    {
        const string source = """
            query GetUser($id: ID!) {
              user(id: $id) {
                ...UserFields
              }
            }

            mutation RenameUser($id: ID!, $name: String!) {
              renameUser(id: $id, name: $name) {
                ...UserFields
              }
            }

            fragment UserFields on User {
              id
              name
            }

            fragment Extra on User {
              email
            }
            """;

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        Assert.Equal(4, doc.Definitions.Count);

        OperationDefinitionNode queryOp = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);
        Assert.Equal(OperationType.Query, queryOp.Operation);
        Assert.Equal("GetUser", queryOp.Name);

        OperationDefinitionNode mutationOp = Assert.IsType<OperationDefinitionNode>(doc.Definitions[1]);
        Assert.Equal(OperationType.Mutation, mutationOp.Operation);
        Assert.Equal("RenameUser", mutationOp.Name);
        Assert.Equal(2, mutationOp.VariableDefinitions.Count);

        FragmentDefinitionNode firstFrag = Assert.IsType<FragmentDefinitionNode>(doc.Definitions[2]);
        Assert.Equal("UserFields", firstFrag.Name);

        FragmentDefinitionNode secondFrag = Assert.IsType<FragmentDefinitionNode>(doc.Definitions[3]);
        Assert.Equal("Extra", secondFrag.Name);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("on")]
    [InlineData("query")]
    [InlineData("mutation")]
    [InlineData("fragment")]
    public void Parse_ContextualKeywordAsOperationAndVariableName_IsAccepted(string keyword)
    {
        string source = $"query {keyword}(${keyword}: {keyword}) {{ a }}";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal(keyword, op.Name);
        VariableDefinitionNode variable = Assert.Single(op.VariableDefinitions);
        Assert.Equal(keyword, variable.Name);
        Assert.Equal(keyword, Assert.IsType<NamedTypeNode>(variable.Type).Name);
    }

    [Fact]
    public void Parse_OperationWithDirectives_AttachesDirectivesToOperation()
    {
        const string source = "query GetUser($flag: Boolean!) @include(if: $flag) @tag(name: \"v1\") { a }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal(2, op.Directives.Count);
        Assert.Equal("include", op.Directives[0].Name);
        ArgumentNode ifArg = Assert.Single(op.Directives[0].Arguments);
        Assert.Equal("if", ifArg.Name);
        Assert.Equal("flag", Assert.IsType<VariableNode>(ifArg.Value).Name);

        Assert.Equal("tag", op.Directives[1].Name);
        ArgumentNode nameArg = Assert.Single(op.Directives[1].Arguments);
        Assert.Equal("v1", Assert.IsType<StringValueNode>(nameArg.Value).Value);
    }

    [Fact]
    public void Parse_TypeWrappers_BuildsNamedListAndNonNullHierarchyWithSpans()
    {
        const string source = "query Types($a: Int, $b: ID!, $c: [String], $d: [Int!], $e: [Int]!, $f: [[ID!]]!) { x }";

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal(6, op.VariableDefinitions.Count);

        NamedTypeNode aType = Assert.IsType<NamedTypeNode>(op.VariableDefinitions[0].Type);
        Assert.Equal("Int", aType.Name);

        NonNullTypeNode bType = Assert.IsType<NonNullTypeNode>(op.VariableDefinitions[1].Type);
        Assert.Equal("ID", Assert.IsType<NamedTypeNode>(bType.InnerType).Name);

        ListTypeNode cType = Assert.IsType<ListTypeNode>(op.VariableDefinitions[2].Type);
        Assert.Equal("String", Assert.IsType<NamedTypeNode>(cType.ElementType).Name);

        ListTypeNode dType = Assert.IsType<ListTypeNode>(op.VariableDefinitions[3].Type);
        NonNullTypeNode dInner = Assert.IsType<NonNullTypeNode>(dType.ElementType);
        Assert.Equal("Int", Assert.IsType<NamedTypeNode>(dInner.InnerType).Name);

        NonNullTypeNode eType = Assert.IsType<NonNullTypeNode>(op.VariableDefinitions[4].Type);
        ListTypeNode eInner = Assert.IsType<ListTypeNode>(eType.InnerType);
        Assert.Equal("Int", Assert.IsType<NamedTypeNode>(eInner.ElementType).Name);

        NonNullTypeNode fType = Assert.IsType<NonNullTypeNode>(op.VariableDefinitions[5].Type);
        ListTypeNode fOuterList = Assert.IsType<ListTypeNode>(fType.InnerType);
        ListTypeNode fInnerList = Assert.IsType<ListTypeNode>(fOuterList.ElementType);
        NonNullTypeNode fInnerNonNull = Assert.IsType<NonNullTypeNode>(fInnerList.ElementType);
        Assert.Equal("ID", Assert.IsType<NamedTypeNode>(fInnerNonNull.InnerType).Name);
    }

    [Fact]
    public void Parse_VariableDefinitionsWithDefaultsAndDirectives_BuildsFullVariableNodes()
    {
        const string source = """
            query Q(
              $noDefault: String,
              $limit: Int = 10 @deprecated(reason: "legacy") @tag,
              $ratio: Float = 1.5,
              $label: String = "abc",
              $flag: Boolean = true,
              $empty: String = null,
              $mode: Mode = FAST,
              $items: [Int] = [1, 2],
              $filter: Filter = { active: true }
            ) {
              users
            }
            """;

        DocumentNode doc = Parser.Parse(source);

        AstTestAssertions.AssertValidDocument(source, doc);
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Assert.Single(doc.Definitions));
        Assert.Equal(9, op.VariableDefinitions.Count);

        VariableDefinitionNode noDefault = op.VariableDefinitions[0];
        Assert.Equal("noDefault", noDefault.Name);
        Assert.Null(noDefault.DefaultValue);
        Assert.Empty(noDefault.Directives);

        VariableDefinitionNode limit = op.VariableDefinitions[1];
        Assert.Equal("limit", limit.Name);
        Assert.Equal("10", Assert.IsType<IntValueNode>(limit.DefaultValue).Value);
        Assert.Equal(2, limit.Directives.Count);
        Assert.Equal("deprecated", limit.Directives[0].Name);
        ArgumentNode reasonArg = Assert.Single(limit.Directives[0].Arguments);
        Assert.Equal("reason", reasonArg.Name);
        Assert.Equal("legacy", Assert.IsType<StringValueNode>(reasonArg.Value).Value);
        Assert.Equal("tag", limit.Directives[1].Name);
        Assert.Empty(limit.Directives[1].Arguments);

        Assert.Equal("1.5", Assert.IsType<FloatValueNode>(op.VariableDefinitions[2].DefaultValue).Value);
        Assert.Equal("abc", Assert.IsType<StringValueNode>(op.VariableDefinitions[3].DefaultValue).Value);
        Assert.True(Assert.IsType<BooleanValueNode>(op.VariableDefinitions[4].DefaultValue).Value);
        Assert.IsType<NullValueNode>(op.VariableDefinitions[5].DefaultValue);
        Assert.Equal("FAST", Assert.IsType<EnumValueNode>(op.VariableDefinitions[6].DefaultValue).Value);
        Assert.Equal(2, Assert.IsType<ListValueNode>(op.VariableDefinitions[7].DefaultValue).Values.Count);
        Assert.Single(Assert.IsType<ObjectValueNode>(op.VariableDefinitions[8].DefaultValue).Fields);
    }

    [Theory]
    [InlineData("", 1, 1, 0)]
    [InlineData("   ", 1, 4, 3)]
    [InlineData("# comment only", 1, 15, 14)]
    [InlineData(",,,", 1, 4, 3)]
    public void Parse_EmptyOrTriviaOnlyDocument_ThrowsUnexpectedEndOfFile(
        string source,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(source, "Unexpected EndOfFile.", expectedLine, expectedColumn, expectedStart);
    }

    [Theory]
    [InlineData("subscription { a }", "Unexpected Name 'subscription'.", 1, 1, 0)]
    [InlineData("type User { id: ID }", "Unexpected Name 'type'.", 1, 1, 0)]
    [InlineData("schema { query: Query }", "Unexpected Name 'schema'.", 1, 1, 0)]
    [InlineData("unknown", "Unexpected Name 'unknown'.", 1, 1, 0)]
    [InlineData("123", "Unexpected Int '123'.", 1, 1, 0)]
    [InlineData("\"desc\" query { a }", "Unexpected String 'desc'.", 1, 1, 0)]
    [InlineData("true", "Unexpected Boolean 'true'.", 1, 1, 0)]
    [InlineData("null", "Unexpected Null 'null'.", 1, 1, 0)]
    [InlineData("($x: Int) { a }", "Unexpected ParenL '('.", 1, 1, 0)]
    [InlineData("{ a } extra", "Unexpected Name 'extra'.", 1, 7, 6)]
    public void Parse_InvalidTopLevelToken_ThrowsSyntaxExceptionWithLocation(
        string source,
        string expectedMessage,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(source, expectedMessage, expectedLine, expectedColumn, expectedStart);
    }

    [Theory]
    [InlineData("query", "Expected BraceL, found EndOfFile.", 1, 6, 5)]
    [InlineData("mutation Create", "Expected BraceL, found EndOfFile.", 1, 16, 15)]
    [InlineData("query Q($x: Int)", "Expected BraceL, found EndOfFile.", 1, 17, 16)]
    [InlineData("query Q @dir", "Expected BraceL, found EndOfFile.", 1, 13, 12)]
    public void Parse_TruncatedOperation_ThrowsExpectedBraceL(
        string source,
        string expectedMessage,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(source, expectedMessage, expectedLine, expectedColumn, expectedStart);
    }

    [Theory]
    [InlineData("query Q() { a }", "Expected Dollar, found ParenR ')'.", 1, 9, 8)]
    [InlineData("query Q(x: Int) { a }", "Expected Dollar, found Name 'x'.", 1, 9, 8)]
    [InlineData("query Q($: Int) { a }", "Expected Name, found Colon ':'.", 1, 10, 9)]
    [InlineData("query Q($x Int) { a }", "Expected Colon, found Name 'Int'.", 1, 12, 11)]
    [InlineData("query Q($x: ) { a }", "Expected Name, found ParenR ')'.", 1, 13, 12)]
    [InlineData("query Q($x: []) { a }", "Expected Name, found BracketR ']'.", 1, 14, 13)]
    [InlineData("query Q($x: [Int) { a }", "Expected BracketR, found ParenR ')'.", 1, 17, 16)]
    [InlineData("query Q($x: Int!!) { a }", "Expected Dollar, found Bang '!'.", 1, 17, 16)]
    [InlineData("query Q($x: Int = ) { a }", "Unexpected ParenR ')'.", 1, 19, 18)]
    [InlineData("query Q($x: Int { a }", "Expected Dollar, found BraceL '{'.", 1, 17, 16)]
    public void Parse_MalformedVariableDefinitionOrType_ThrowsSyntaxExceptionWithLocation(
        string source,
        string expectedMessage,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        AstTestAssertions.AssertSyntaxError(source, expectedMessage, expectedLine, expectedColumn, expectedStart);
    }
}
