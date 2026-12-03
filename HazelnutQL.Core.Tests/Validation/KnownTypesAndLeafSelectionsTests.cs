using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Validation;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Validation;

public class KnownTypesAndLeafSelectionsTests
{
    private static GqlSchema CreateRichSchema(bool includeMutation = false)
    {
        SchemaBuilder builder = SchemaBuilder.Create();

        ObjectType user = builder.Object("User", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String.NonNull()));

        ObjectType article = builder.Object("Article", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("title", ScalarTypes.String.NonNull()));

        ObjectType comment = builder.Object("Comment", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("body", ScalarTypes.String.NonNull()));

        UnionType searchResult = builder.Union("SearchResult", _ => null, user, article);
        UnionType mediaResult = builder.Union("MediaResult", _ => null, article, comment);
        UnionType commentOnly = builder.Union("CommentOnly", _ => null, comment);

        builder.Query("Query", q => q
            .Field("user", user, arguments: new ArgumentDefinition("id", ScalarTypes.ID.NonNull()))
            .Field("users", user.ListOf(), arguments: new ArgumentDefinition("limit", ScalarTypes.Int.NonNull(), 10))
            .Field("search", searchResult.ListOf(), arguments: new ArgumentDefinition("term", ScalarTypes.String.NonNull()))
            .Field("media", mediaResult)
            .Field("commentOnly", commentOnly)
            .Field("comment", comment));

        if (includeMutation)
        {
            builder.Mutation("Mutation", m => m.Field("ping", ScalarTypes.Boolean));
        }

        return builder.Build();
    }

    [Fact]
    public void KnownTypeNamesRule_NullArguments_ThrowArgumentNullException()
    {
        GqlSchema schema = CreateRichSchema();
        DocumentNode doc = Parser.Parse("{ comment { id } }");
        ValidationContext context = new(schema, doc);
        KnownTypeNamesRule rule = new();

        OperationDefinitionNode op = new() { SelectionSet = new SelectionSetNode() };
        VariableDefinitionNode varDef = new() { Name = "x", Type = new NamedTypeNode { Name = "Int" } };
        FragmentDefinitionNode frag = new()
        {
            Name = "F",
            TypeCondition = new NamedTypeNode { Name = "User" },
            SelectionSet = new SelectionSetNode()
        };
        FieldNode field = new() { Name = "id" };
        InlineFragmentNode inline = new() { SelectionSet = new SelectionSetNode() };
        FragmentSpreadNode spread = new() { Name = "F" };
        DirectiveNode directive = new() { Name = "skip" };

        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.Validate(null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterOperation(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterOperation(op, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterVariableDefinition(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterVariableDefinition(varDef, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterFragmentDefinition(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterFragmentDefinition(frag, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterField(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterField(field, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterInlineFragment(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterInlineFragment(inline, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterFragmentSpread(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterFragmentSpread(spread, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterDirective(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterDirective(directive, null!)).ParamName);
    }

    [Fact]
    public void KnownTypeNamesRule_MutationWithAndWithoutSchemaMutation_ValidatesCorrectly()
    {
        DocumentNode doc = Parser.Parse("mutation { ping }");

        IReadOnlyList<GraphQLError> withoutMutation = new ValidationEngine([new KnownTypeNamesRule()])
            .Validate(CreateRichSchema(includeMutation: false), doc);
        IReadOnlyList<GraphQLError> withMutation = new ValidationEngine([new KnownTypeNamesRule()])
            .Validate(CreateRichSchema(includeMutation: true), doc);

        Assert.Contains(withoutMutation, e => e.Message.Contains("Schema is not configured for mutations.", StringComparison.Ordinal));
        Assert.Empty(withMutation);
    }

    [Fact]
    public void KnownTypeNamesRule_VariableWithUnknownOrNonInputType_ReportsErrors()
    {
        GqlSchema schema = CreateRichSchema();
        DocumentNode doc = Parser.Parse("""
            query($unknown: [Ghost!], $obj: User, $union: SearchResult) {
              comment { id }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new KnownTypeNamesRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Unknown type in variable '$unknown'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$obj' cannot have non-input type 'User'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$union' cannot have non-input type 'SearchResult'.", StringComparison.Ordinal));
    }

    [Fact]
    public void KnownTypeNamesRule_FragmentDefinitionWithUnknownOrScalarType_ReportsErrors()
    {
        GqlSchema schema = CreateRichSchema();
        DocumentNode doc = Parser.Parse("""
            { comment { id } }
            fragment UnknownFrag on Ghost { id }
            fragment ScalarFrag on String { id }
            fragment UnionFrag on SearchResult { ... on User { id } }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new KnownTypeNamesRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Unknown type 'Ghost' in fragment 'UnknownFrag'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fragment 'ScalarFrag' cannot condition on non-composite type 'String'.", StringComparison.Ordinal));
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void KnownTypeNamesRule_InlineFragmentErrorsAndCompatibilityMatrix_ValidatesAllCases()
    {
        GqlSchema schema = CreateRichSchema();
        DocumentNode doc = Parser.Parse("""
            {
              user(id: "1") {
                name { ... { x } }
                ... on Ghost { id }
                ... on Int { x }
                ... on Article { title }
                ... on SearchResult { ... on User { id } }
                ... on MediaResult { ... on Article { title } }
                ... @include(if: true) { id }
              }
              search(term: "x") {
                ... on User { id }
                ... on Comment { id }
                ... on MediaResult { ... on Article { title } }
                ... on CommentOnly { ... on Comment { id } }
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new KnownTypeNamesRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Fragments cannot be applied to scalar type 'String'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Unknown type 'Ghost' in inline fragment.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Inline fragment cannot condition on non-composite type 'Int'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("objects of type 'User' can never be of type 'Article'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("objects of type 'User' can never be of type 'MediaResult'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("objects of type 'SearchResult' can never be of type 'Comment'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("objects of type 'SearchResult' can never be of type 'CommentOnly'.", StringComparison.Ordinal));
        Assert.Equal(7, errors.Count);
    }

    [Fact]
    public void KnownTypeNamesRule_NamedFragmentSpreads_ValidateScalarTargetMissingTargetAndCompatibility()
    {
        GqlSchema schema = CreateRichSchema();
        DocumentNode doc = Parser.Parse("""
            {
              user(id: "1") {
                name { ...UserFields }
                ...MissingFrag
                ...ArticleFields
                ...SearchUnionFields
              }
              search(term: "x") {
                ...UserFields
                ...CommentFields
              }
            }
            fragment UserFields on User { id }
            fragment ArticleFields on Article { title }
            fragment CommentFields on Comment { body }
            fragment SearchUnionFields on SearchResult { ... on User { id } }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new KnownTypeNamesRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Fragment 'UserFields' cannot be applied to scalar type 'String'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Unknown fragment 'MissingFrag'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fragment 'ArticleFields' cannot be spread here as objects of type 'User' can never be of type 'Article'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fragment 'CommentFields' cannot be spread here as objects of type 'SearchResult' can never be of type 'Comment'.", StringComparison.Ordinal));
        Assert.Equal(4, errors.Count);
    }

    [Fact]
    public void KnownTypeNamesRule_Directives_ValidateNamesLocationsArgumentsAndUniqueness()
    {
        GqlSchema schema = CreateRichSchema(includeMutation: true);
        DocumentNode doc = Parser.Parse("""
            query Q($v: Int @skip(if: true)) @include(if: true) @skip(if: false) @skip(if: true) {
              comment @custom @skip(if: true, if: false) @include(extra: 1) {
                id @skip(if: true) @include(if: false) @skip(if: false)
                ...F @skip(if: true)
                ... on Comment @include(if: true) {
                  body
                }
              }
            }
            mutation M @skip(if: true) {
              ping
            }
            fragment F on Comment @include(if: true) {
              id
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new KnownTypeNamesRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Directive '@skip' may not be used on VariableDefinition.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Directive '@include' may not be used on Query.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Directive '@skip' may not be used on Query.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("The directive '@skip' can only be used once at this location.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Unknown directive '@custom'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Duplicate argument 'if' on directive '@skip'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Unknown argument 'extra' on directive '@include'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Directive '@include' is missing required 'if' argument.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Directive '@skip' may not be used on Mutation.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Directive '@include' may not be used on FragmentDefinition.", StringComparison.Ordinal));
    }

    [Fact]
    public void LeafFieldSelectionsRule_NullArguments_ThrowArgumentNullException()
    {
        GqlSchema schema = CreateRichSchema();
        ValidationContext context = new(schema, Parser.Parse("{ comment { id } }"));
        LeafFieldSelectionsRule rule = new();
        FieldNode field = new() { Name = "id" };

        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.Validate(null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterField(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterField(field, null!)).ParamName);
    }

    [Fact]
    public void LeafFieldSelectionsRule_UnionDirectFieldAndMissingOrExtraSelections_ReportsErrors()
    {
        GqlSchema schema = CreateRichSchema();
        DocumentNode doc = Parser.Parse("""
            {
              search(term: "x") {
                id
              }
              media
              comment {
                id {
                  sub
                }
                nonExistent
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new LeafFieldSelectionsRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Cannot query field 'id' on union type 'SearchResult'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Field 'media' of type 'MediaResult' must have a selection of subfields.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Field 'id' must not have a selection since type 'ID' has no subfields.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Cannot query field 'nonExistent' on type 'Comment'.", StringComparison.Ordinal));
        Assert.Equal(4, errors.Count);
    }

    [Fact]
    public void LeafFieldSelectionsRule_FieldArguments_ValidatesDuplicatesUnknownAndRequiredWithoutDefault()
    {
        GqlSchema schema = CreateRichSchema();
        DocumentNode doc = Parser.Parse("""
            {
              a: user { id }
              b: user(id: "1", id: "2", extra: 99) { id }
              c: users { id }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new LeafFieldSelectionsRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Field 'user' argument 'id' of type 'ID!' is required, but it was not provided.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Duplicate argument 'id' on field 'user'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Unknown argument 'extra' on field 'user'.", StringComparison.Ordinal));
        Assert.Equal(3, errors.Count);
    }
}
