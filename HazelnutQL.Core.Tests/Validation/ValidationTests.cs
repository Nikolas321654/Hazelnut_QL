using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;
using HazelnutQL.Core.Validation.Interfaces;

namespace HazelnutQL.Core.Tests.Validation;

public class ValidationTests
{
    private sealed class NoOpAstVisitor : IASTVisitor;

    private sealed class RecordingRule : IValidationRule
    {
        public int CallCount { get; private set; }

        public void Validate(ValidationContext context) => CallCount++;
    }

    private sealed class StackRecordingVisitor : IASTVisitor
    {
        public string? ObservedFieldParentType { get; private set; }
        public string? ObservedFieldName { get; private set; }
        public DirectiveLocation? ObservedFieldDirectiveLocation { get; private set; }
        public DirectiveLocation? ObservedOperationDirectiveLocation { get; private set; }
        public DirectiveLocation? ObservedVariableDirectiveLocation { get; private set; }
        public DirectiveLocation? ObservedFragmentDirectiveLocation { get; private set; }
        public DirectiveLocation? ObservedSpreadDirectiveLocation { get; private set; }
        public DirectiveLocation? ObservedInlineDirectiveLocation { get; private set; }

        public void EnterOperation(OperationDefinitionNode node, ValidationContext context) =>
            ObservedOperationDirectiveLocation = context.CurrentDirectiveLocation;

        public void EnterField(FieldNode node, ValidationContext context)
        {
            if (node.Name == "name")
            {
                ObservedFieldParentType = context.ParentType?.Name;
                ObservedFieldName = context.CurrentField?.Name;
            }
        }

        public void EnterDirective(DirectiveNode node, ValidationContext context)
        {
            switch (node.Name)
            {
                case "opDir":
                    ObservedOperationDirectiveLocation = context.CurrentDirectiveLocation;
                    break;
                case "varDir":
                    ObservedVariableDirectiveLocation = context.CurrentDirectiveLocation;
                    break;
                case "fieldDir":
                    ObservedFieldDirectiveLocation = context.CurrentDirectiveLocation;
                    break;
                case "fragDir":
                    ObservedFragmentDirectiveLocation = context.CurrentDirectiveLocation;
                    break;
                case "spreadDir":
                    ObservedSpreadDirectiveLocation = context.CurrentDirectiveLocation;
                    break;
                case "inlineDir":
                    ObservedInlineDirectiveLocation = context.CurrentDirectiveLocation;
                    break;
            }
        }
    }

    private static Schema CreateTestSchema()
    {
        SchemaBuilder builder = SchemaBuilder.Create();

        ObjectType user = builder.Object("User", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String.NonNull())
            .Field("age", ScalarTypes.Int));

        ObjectType article = builder.Object("Article", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("title", ScalarTypes.String.NonNull()));

        UnionType searchResult = builder.Union("SearchResult", _ => null, user, article);

        builder.Query("Query", q => q
            .Field("user", user, arguments: new ArgumentDefinition("id", ScalarTypes.ID.NonNull()))
            .Field("users", user.ListOf(), arguments: new ArgumentDefinition("limit", ScalarTypes.Int, 10))
            .Field("search", searchResult.ListOf(), arguments: new ArgumentDefinition("term", ScalarTypes.String.NonNull())));

        return builder.Build();
    }

    [Fact]
    public void ValidationEngine_DefaultRules_ContainsAllEightRulesInPipeline()
    {
        IReadOnlyList<IValidationRule> rules = ValidationEngine.DefaultRules();

        Assert.Equal(8, rules.Count);
    }

    [Fact]
    public void ValidationEngine_NullArguments_ThrowArgumentNullException()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("{ user(id: \"1\") { id } }");
        ValidationEngine engine = new();

        Assert.Equal("schema", Assert.Throws<ArgumentNullException>(() => engine.Validate(null!, doc)).ParamName);
        Assert.Equal("document", Assert.Throws<ArgumentNullException>(() => engine.Validate(schema, null!)).ParamName);
    }

    [Fact]
    public void ValidationEngine_DocumentWithoutOperations_ReportsErrorWithoutRunningRules()
    {
        Schema schema = CreateTestSchema();
        RecordingRule customRule = new();
        ValidationEngine engine = new([customRule]);

        IReadOnlyList<GraphQLError> emptyDocErrors = engine.Validate(schema, new DocumentNode());
        IReadOnlyList<GraphQLError> fragmentOnlyErrors = engine.Validate(schema, Parser.Parse("fragment F on User { id }"));

        Assert.Contains(emptyDocErrors, e => e.Message.Contains("Document must contain at least one operation.", StringComparison.Ordinal));
        Assert.Contains(fragmentOnlyErrors, e => e.Message.Contains("Document must contain at least one operation.", StringComparison.Ordinal));
        Assert.Equal(0, customRule.CallCount);
    }

    [Fact]
    public void ValidationEngine_ValidQuery_ProducesNoErrors()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query GetUser($id: ID!, $showAge: Boolean = true) {
              user(id: $id) {
                id
                ...UserName
                age @include(if: $showAge)
              }
            }
            fragment UserName on User {
              name
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine().Validate(schema, doc);

        Assert.Empty(errors);
    }

    [Fact]
    public void ValidationContext_ConstructorGuards_ThrowForNullArguments()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("{ user(id: \"1\") { id } }");

        Assert.Equal("schema", Assert.Throws<ArgumentNullException>(() => new ValidationContext(null!, doc)).ParamName);
        Assert.Equal("document", Assert.Throws<ArgumentNullException>(() => new ValidationContext(schema, null!)).ParamName);
        Assert.Equal("maxExpandedDepth", Assert.Throws<ArgumentOutOfRangeException>(() => new ExecutionLimits(maxExpandedDepth: 0)).ParamName);
        Assert.Equal("maxExpandedDepth", Assert.Throws<ArgumentOutOfRangeException>(() => new ExecutionLimits(maxExpandedDepth: -1)).ParamName);
    }

    [Fact]
    public void ValidationContext_DuplicateFragmentDefinitions_ReportsErrorOnConstruction()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            { user(id: "1") { ...F } }
            fragment F on User { id }
            fragment F on User { name }
            """);

        ValidationContext context = new(schema, doc);

        Assert.Single(context.Fragments);
        GraphQLError error = Assert.Single(context.Errors);
        Assert.Contains("Duplicate fragment definition 'F'.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidationContext_NullHelpersAndUnwrap_BehaveAsContracted()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("{ user(id: \"1\") { id } }");
        ValidationContext context = new(schema, doc);

        Assert.Null(ValidationContext.Unwrap(null));
        Assert.Same(ScalarTypes.Int, ValidationContext.Unwrap(ScalarTypes.Int.NonNull().ListOf()));
        Assert.Equal("typeNode", Assert.Throws<ArgumentNullException>(() => context.ResolveTypeNode(null!)).ParamName);
        Assert.Equal("visitor", Assert.Throws<ArgumentNullException>(() => context.Walk(null!)).ParamName);
    }

    [Fact]
    public void ValidationContext_WalkWithNoOpAndRecordingVisitor_ExercisesAllVisitorHooksAndResetsStacks()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query Q($id: ID! @varDir) @opDir {
              user(id: $id) @fieldDir {
                id
                ...UserFields @spreadDir
                ... on User @inlineDir {
                  name
                }
                ... {
                  age
                }
              }
            }
            fragment UserFields on User @fragDir {
              name
            }
            """);

        ValidationContext context = new(schema, doc);
        context.Walk(new NoOpAstVisitor());

        StackRecordingVisitor recorder = new();
        context.Walk(recorder);

        Assert.Equal("User", recorder.ObservedFieldParentType);
        Assert.Equal("name", recorder.ObservedFieldName);
        Assert.Equal(DirectiveLocation.Query, recorder.ObservedOperationDirectiveLocation);
        Assert.Equal(DirectiveLocation.VariableDefinition, recorder.ObservedVariableDirectiveLocation);
        Assert.Equal(DirectiveLocation.Field, recorder.ObservedFieldDirectiveLocation);
        Assert.Equal(DirectiveLocation.FragmentDefinition, recorder.ObservedFragmentDirectiveLocation);
        Assert.Equal(DirectiveLocation.FragmentSpread, recorder.ObservedSpreadDirectiveLocation);
        Assert.Equal(DirectiveLocation.InlineFragment, recorder.ObservedInlineDirectiveLocation);

        Assert.Null(context.CurrentType);
        Assert.Null(context.ParentType);
        Assert.Null(context.CurrentField);
        Assert.Null(context.CurrentDirectiveLocation);
    }

    [Fact]
    public void ValidationContext_WalkExceedingMaxDepth_ReportsDepthErrorAcrossOperationFragmentFieldAndInline()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            {
              user(id: "1") {
                ... on User {
                  name
                }
              }
            }
            fragment F on User {
              ... on User {
                id
              }
            }
            """);

        ValidationContext context = new(schema, doc, new ExecutionLimits(maxExpandedDepth: 1));
        context.Walk(new NoOpAstVisitor());

        Assert.Contains(context.Errors, e => e.Message.Contains("Query exceeds maximum validation nesting depth of 1.", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidationContext_WalkExceedingMaxDepthAtRootOperationAndFragment_StopsImmediately()
    {
        Schema schema = CreateTestSchema();
        SourceLocation loc = new(1, 1, 0, 5);
        DocumentNode doc = new()
        {
            Definitions =
            [
                new OperationDefinitionNode
                {
                    Location = loc,
                    Operation = OperationType.Query,
                    SelectionSet = new SelectionSetNode
                    {
                        Selections =
                        [
                            new FieldNode
                            {
                                Name = "user",
                                SelectionSet = new SelectionSetNode
                                {
                                    Selections =
                                    [
                                        new FieldNode
                                        {
                                            Name = "nested",
                                            SelectionSet = new SelectionSetNode { Selections = [new FieldNode { Name = "id" }] }
                                        }
                                    ]
                                }
                            }
                        ]
                    }
                },
                new FragmentDefinitionNode
                {
                    Location = new SourceLocation(2, 1, 6, 12),
                    Name = "F",
                    TypeCondition = new NamedTypeNode { Name = "User" },
                    SelectionSet = new SelectionSetNode
                    {
                        Selections =
                        [
                            new FieldNode
                            {
                                Name = "nested",
                                SelectionSet = new SelectionSetNode
                                {
                                    Selections =
                                    [
                                        new FieldNode
                                        {
                                            Name = "deep",
                                            SelectionSet = new SelectionSetNode { Selections = [new FieldNode { Name = "id" }] }
                                        }
                                    ]
                                }
                            }
                        ]
                    }
                }
            ]
        };

        ValidationContext context = new(schema, doc, new ExecutionLimits(maxExpandedDepth: 1));
        context.Walk(new NoOpAstVisitor());

        Assert.Contains(context.Errors, e => e.Message.Contains("Query exceeds maximum validation nesting depth of 1.", StringComparison.Ordinal));

        DocumentNode nestedDoc = Parser.Parse("{ user(id: \"1\") { ... on User { ... on User { ... on User { id } } } } }");
        ValidationContext shallowContext = new(schema, nestedDoc, new ExecutionLimits(maxExpandedDepth: 2));
        shallowContext.Walk(new NoOpAstVisitor());
        Assert.Contains(shallowContext.Errors, e => e.Message.Contains("Query exceeds maximum validation nesting depth of 2.", StringComparison.Ordinal));
    }

    [Fact]
    public void OperationDefinitionsRule_NullContext_ThrowsArgumentNullException()
    {
        OperationDefinitionsRule rule = new();
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.Validate(null!)).ParamName);
    }

    [Fact]
    public void OperationDefinitionsRule_MultipleNamedOperationsWithDistinctNames_Succeeds()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Mutation("Mutation", m => m.Field("pong", ScalarTypes.String))
            .Build();
        DocumentNode doc = Parser.Parse("query First { ping } mutation Second { pong }");

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OperationDefinitionsRule()]).Validate(schema, doc);

        Assert.Empty(errors);
    }

    [Fact]
    public void OperationDefinitionsRule_AnonymousOperationWithOtherOperations_ReportsError()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("{ user(id: \"1\") { id } } query Named { users { id } }");

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OperationDefinitionsRule()]).Validate(schema, doc);

        GraphQLError error = Assert.Single(errors);
        Assert.Contains("This anonymous operation must be the only defined operation.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OperationDefinitionsRule_DuplicateOperationNames_ReportsError()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Mutation("Mutation", m => m.Field("pong", ScalarTypes.String))
            .Build();
        DocumentNode doc = Parser.Parse("query Dup { ping } mutation Dup { pong }");

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OperationDefinitionsRule()]).Validate(schema, doc);

        GraphQLError error = Assert.Single(errors);
        Assert.Contains("There can be only one operation named 'Dup'.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoFragmentCyclesRule_NullContext_ThrowsArgumentNullException()
    {
        NoFragmentCyclesRule rule = new();
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.Validate(null!)).ParamName);
    }

    [Fact]
    public void NoFragmentCyclesRule_DiamondDagAndMissingFragment_ProducesNoCycleErrors()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            {
              user(id: "1") {
                ...A
              }
            }
            fragment A on User {
              ...B
              ...C
            }
            fragment B on User {
              ...Leaf
            }
            fragment C on User {
              ...Leaf
              ...Missing
            }
            fragment Leaf on User {
              id
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new NoFragmentCyclesRule()]).Validate(schema, doc);

        Assert.Empty(errors);
    }

    [Fact]
    public void NoFragmentCyclesRule_DirectAndNestedInlineOrFieldCycles_ReportsCycleErrors()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            {
              user(id: "1") {
                ...FragA
                ...Self
              }
            }
            fragment Self on User {
              ... on User {
                ...Self
              }
            }
            fragment FragA on User {
              userField: id
              ...FragB
            }
            fragment FragB on User {
              ... on User {
                ...FragA
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new NoFragmentCyclesRule()]).Validate(schema, doc);

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Contains("fragment cycle detected", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void NoFragmentCyclesRule_NestedFieldSelectionAndMaxDepthCutoff_HandlesBoundedTraversal()
    {
        Schema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            {
              user(id: "1") {
                ...Outer
              }
            }
            fragment Outer on Query {
              user(id: "1") {
                ...Outer
              }
            }
            """);

        ValidationContext normalContext = new(schema, doc);
        new NoFragmentCyclesRule().Validate(normalContext);
        Assert.Contains(normalContext.Errors, e => e.Message.Contains("Cannot spread fragment 'Outer' within itself", StringComparison.Ordinal));

        DocumentNode deepDoc = Parser.Parse("""
            { user(id: "1") { ...Outer } }
            fragment Outer on Query {
              user(id: "1") {
                user(id: "1") {
                  ...Outer
                }
              }
            }
            """);
        ValidationContext deepContext = new(schema, deepDoc, new ExecutionLimits(maxExpandedDepth: 1));
        new NoFragmentCyclesRule().Validate(deepContext);
        Assert.Contains(deepContext.Errors, e => e.Message.Contains("Cannot spread fragment 'Outer' within itself", StringComparison.Ordinal));
    }
}
