using System.Text.Json;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Tests.Validation;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Execution;

public class SpecAlgorithmAndSabotageTests
{
    private static Schema CreateSpecSchema()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType user = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), ctx => ((IReadOnlyDictionary<string, object?>)ctx.Source!)["id"])
            .Field("name", ScalarTypes.String.NonNull(), ctx =>
            {
                IReadOnlyDictionary<string, object?> src = (IReadOnlyDictionary<string, object?>)ctx.Source!;
                if (src.TryGetValue("throwName", out object? flag) && flag is true)
                {
                    throw new InvalidOperationException("UserNameBoom");
                }

                return src["name"];
            }));
        ObjectType article = builder.Object("Article", a => a
            .Field("title", ScalarTypes.String.NonNull(), ctx => ((IReadOnlyDictionary<string, object?>)ctx.Source!)["title"]));
        UnionType search = builder.Union("SearchResult",
            v => ((IReadOnlyDictionary<string, object?>)v)["kind"] as string == "User" ? user : article,
            user, article);

        return builder
            .Query("Query", q => q
                .Field("a", ScalarTypes.String, _ => "A")
                .Field("b", ScalarTypes.String, _ => "B")
                .Field("c", ScalarTypes.String, _ => "C")
                .Field("echo", ScalarTypes.String,
                    ctx => ctx.Arguments.TryGetValue("v", out object? v) ? $"{v}" : "absent",
                    new ArgumentDefinition("v", ScalarTypes.Int))
                .Field("withDefault", ScalarTypes.String,
                    ctx => $"{ctx.Arguments["n"]}",
                    new ArgumentDefinition("n", ScalarTypes.Int, JsonSerializer.Deserialize<JsonElement>("42")))
                .Field("count", ScalarTypes.Int,
                    ctx => ((IEnumerable<object?>)ctx.Arguments["ids"]!).Count(),
                    new ArgumentDefinition("ids", ScalarTypes.Int.ListOf()))
                .Field("reqIds", ScalarTypes.Int,
                    ctx => ((IEnumerable<object?>)ctx.Arguments["ids"]!).Count(),
                    new ArgumentDefinition("ids", ScalarTypes.ID.NonNull().ListOf()))
                .Field("nested", ScalarTypes.String,
                    ctx => Describe(ctx.Arguments["m"]),
                    new ArgumentDefinition("m", ScalarTypes.Int.ListOf().ListOf()))
                .Field("users", user.ListOf(), _ => new object[]
                {
                    new Dictionary<string, object?> { ["id"] = "1", ["name"] = "Alice" },
                    new Dictionary<string, object?> { ["id"] = "2", ["name"] = "Bob", ["throwName"] = true }
                })
                .Field("search", search.ListOf(), _ => new object[]
                {
                    new Dictionary<string, object?> { ["kind"] = "User", ["id"] = "1", ["name"] = "Alice" },
                    new Dictionary<string, object?> { ["kind"] = "Article", ["title"] = "News" }
                }))
            .Mutation("Mutation", m => m
                .Field("failFirst", ScalarTypes.String, _ => throw new InvalidOperationException("MutationBoom"))
                .Field("runSecond", ScalarTypes.String, _ => "done"))
            .Build();
    }

    private static string Describe(object? value) => value switch
    {
        null => "null",
        IEnumerable<object?> list => "[" + string.Join(", ", list.Select(Describe)) + "]",
        _ => $"{value}"
    };

    // Sabotage 12: @skip and @include all 4 combinations in both orders.
    [Theory]
    [InlineData("{ a @skip(if: true) @include(if: true) b }", """{"b":"B"}""")]
    [InlineData("{ a @include(if: true) @skip(if: true) b }", """{"b":"B"}""")]
    [InlineData("{ a @skip(if: true) @include(if: false) b }", """{"b":"B"}""")]
    [InlineData("{ a @skip(if: false) @include(if: false) b }", """{"b":"B"}""")]
    [InlineData("{ a @skip(if: false) @include(if: true) b }", """{"a":"A","b":"B"}""")]
    [InlineData("{ a @include(if: true) @skip(if: false) b }", """{"a":"A","b":"B"}""")]
    public async Task Directives_SkipAndIncludeMatrix_EnforcesBothWithoutPrecedence(string query, string expectedJson)
    {
        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(CreateSpecSchema(), query);
        ExecutionTestAssertions.AssertSuccess(result, expectedJson);
    }

    // Sabotage 15: single value coercion into nested lists.
    [Theory]
    [InlineData("{ nested(m: 1) }", """{"nested":"[[1]]"}""")]
    [InlineData("{ nested(m: [1, 2]) }", """{"nested":"[[1], [2]]"}""")]
    [InlineData("{ nested(m: [[1], 2]) }", """{"nested":"[[1], [2]]"}""")]
    public async Task Coercion_SingleValueIntoNestedList_WrapsOncePerListLevel(string query, string expectedJson)
    {
        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(CreateSpecSchema(), query);
        ExecutionTestAssertions.AssertSuccess(result, expectedJson);
    }

    // Sabotage 16 & 64: variable type compatibility in list and directive positions.
    [Theory]
    [InlineData("query Q($i: Int) { count(ids: $i) }",
        "Variable '$i' of type 'Int' used in position expecting type '[Int]'.", 1, 31)]
    [InlineData("query Q($f: Int) { a @skip(if: $f) }",
        "Variable '$f' of type 'Int' used in position expecting type 'Boolean!'.", 1, 32)]
    [InlineData("query Q($f: Int) { a @include(if: $f) }",
        "Variable '$f' of type 'Int' used in position expecting type 'Boolean!'.", 1, 35)]
    public void VariablesRule_ListAndDirectiveTypeMismatches_ReportExactErrorAndLocation(
        string query,
        string expectedMessage,
        int expectedLine,
        int expectedColumn)
    {
        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new VariablesRule()])
            .Validate(CreateSpecSchema(), Parser.Parse(query));

        ValidationTestAssertions.AssertErrors(errors, (expectedMessage, expectedLine, expectedColumn));
    }

    // Sabotage 19: two operations sharing a fragment track variable usage independently.
    [Fact]
    public async Task TwoOperationsSharingFragment_ValidateAndExecuteSecondOperationVariables()
    {
        const string query =
            "query A($v: Int) { ...F } query B($v: Int) { ...F } fragment F on Query { echo(v: $v) }";

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            CreateSpecSchema(),
            query,
            new Dictionary<string, object?> { ["v"] = 3 },
            operationName: "B");

        ExecutionTestAssertions.AssertSuccess(result, """{"echo":"3"}""");
    }

    // Sabotages 25, 27, 29: exact key order, alias in error path, list index in error path.
    [Fact]
    public async Task ResultShape_PreservesFieldOrderAliasErrorPathAndListIndexPath()
    {
        ExecutionResult orderResult = await new GraphQLEngine().ExecuteAsync(CreateSpecSchema(), "{ c a b }");
        ExecutionTestAssertions.AssertSuccess(orderResult, """{"c":"C","a":"A","b":"B"}""");

        ExecutionResult aliasAndListResult = await new GraphQLEngine().ExecuteAsync(
            CreateSpecSchema(),
            "{ people: users { id fullName: name } }");
        ExecutionTestAssertions.AssertResult(
            aliasAndListResult,
            """{"people":[{"id":"1","fullName":"Alice"},null]}""",
            new ExpectedError("UserNameBoom", 1, 22, ["people", 1, "fullName"]));
    }

    // Sabotage 26: named fragment type condition on union members.
    [Fact]
    public async Task Union_NamedFragmentSpread_AppliesOnlyToMatchingConcreteType()
    {
        const string query = """
            {
              search {
                ...UserFields
                ... on Article { title }
              }
            }
            fragment UserFields on User { name }
            """;

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(CreateSpecSchema(), query);
        ExecutionTestAssertions.AssertSuccess(result, """{"search":[{"name":"Alice"},{"title":"News"}]}""");
    }

    // Sabotage 28: failing mutation field still runs subsequent mutation fields.
    [Fact]
    public async Task Mutation_FailingFirstField_ExecutesSubsequentFields()
    {
        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            CreateSpecSchema(),
            "mutation { failFirst runSecond }");

        ExecutionTestAssertions.AssertResult(
            result,
            """{"failFirst":null,"runSecond":"done"}""",
            new ExpectedError("MutationBoom", 1, 12, ["failFirst"]));
    }

    // Sabotage 30: resolver fault after await.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResolverFault_SyncAndAfterAwait_RecordsExecutionError(bool afterAwait)
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("f", ScalarTypes.String, async _ =>
                {
                    if (afterAwait)
                    {
                        await Task.Yield();
                    }

                    throw new InvalidOperationException("AsyncBoom");
                })
                .Field("ok", ScalarTypes.String, _ => "ok"))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, "{ f ok }");

        ExecutionTestAssertions.AssertResult(
            result,
            """{"f":null,"ok":"ok"}""",
            new ExpectedError("AsyncBoom", 1, 3, ["f"]));
    }

    // Sabotages 51, 53, 55, 68, 70: exact validation error messages and locations.
    [Fact]
    public void Validation_LiteralValuesAndNamedFragmentFields_ReportExactErrorsAndLocations()
    {
        Schema schema = CreateSpecSchema();

        ValidationTestAssertions.AssertValid(
            new ValidationEngine().Validate(schema, Parser.Parse("query($x: [Int] = 7) { count(ids: $x) }")));

        ValidationTestAssertions.AssertErrors(
            new ValidationEngine().Validate(schema, Parser.Parse("query($x: [Int!] = [1, null]) { count(ids: $x) }")),
            ("Expected value of type 'Int!', found null.", 1, 24));

        ValidationTestAssertions.AssertErrors(
            new ValidationEngine().Validate(schema, Parser.Parse("{ echo(v: 99999999999999) }")),
            ("Int cannot represent non 32-bit signed integer value: 99999999999999", 1, 11));

        ValidationTestAssertions.AssertErrors(
            new ValidationEngine().Validate(schema, Parser.Parse("{ ...F } fragment F on Query { nonExistent }")),
            ("Cannot query field 'nonExistent' on type 'Query'.", 1, 32));
    }

    // Sabotages 54 & 67: depth guards in ValuesOfCorrectTypeRule and all node kinds in ValidationContext.
    [Fact]
    public void ValidationDepthGuards_EnforceLimitsOnValuesAndEveryNodeKind()
    {
        Schema schema = CreateSpecSchema();

        IReadOnlyList<GraphQLError> valueDepthErrors = new ValidationEngine([new ValuesOfCorrectTypeRule()])
            .Validate(schema, Parser.Parse("query($x: [[[Int]]] = [[[1]]]) { a }"), new ExecutionLimits(maxValueDepth: 1));
        ValidationTestAssertions.AssertErrors(
            valueDepthErrors,
            ("Value exceeds maximum nesting depth of 1.", 1, 25));

        ValidationContext fragCtx = new(
            schema,
            Parser.Parse("{ ...F } fragment F on Query { ... on Query { ... on Query { a } } }"),
            new ExecutionLimits(maxExpandedDepth: 1));
        fragCtx.Walk(new NoOpVisitor());
        Assert.Contains(fragCtx.Errors, e => e.Message == "Query exceeds maximum validation nesting depth of 1.");
    }

    // Sabotages 52, 59, 65, 66, 71, 72.
    [Fact]
    public async Task CoercionAndExecutionErrors_ReportExactMessagesLocationsAndMultipleValidationErrors()
    {
        Schema schema = CreateSpecSchema();
        GraphQLEngine engine = new();

        // Sabotage 59 & 66: invalid non-null variable value message and location.
        ExecutionResult invalidVar = await engine.ExecuteAsync(
            schema,
            "query($v: Int) { echo(v: $v) }",
            new Dictionary<string, object?> { ["v"] = "not-an-int" });
        ExecutionTestAssertions.AssertRequestError(
            invalidVar,
            new ExpectedError("Int cannot represent value: not-an-int", 1, 7));

        // Sabotage 71: null inside [ID!] variable.
        ExecutionResult nullListItem = await engine.ExecuteAsync(
            schema,
            "query($ids: [ID!]) { reqIds(ids: $ids) }",
            new Dictionary<string, object?> { ["ids"] = new object?[] { "1", null } });
        ExecutionTestAssertions.AssertRequestError(
            nullListItem,
            new ExpectedError("Expected non-null value for '$ids' of type 'ID!'.", 1, 7));

        // Sabotage 65: schema default (JsonElement 42) is coerced to int before reaching resolver.
        ExecutionResult defaultCoerced = await engine.ExecuteAsync(schema, "{ withDefault }");
        ExecutionTestAssertions.AssertSuccess(defaultCoerced, """{"withDefault":"42"}""");

        // Sabotage 52: execution error carries exact location.
        ExecutionResult execLoc = await engine.ExecuteAsync(schema, "mutation { failFirst }");
        ExecutionTestAssertions.AssertResult(
            execLoc,
            """{"failFirst":null}""",
            new ExpectedError("MutationBoom", 1, 12, ["failFirst"]));

        // Sabotage 72: multiple validation errors are all returned.
        ExecutionResult multiValidation = await engine.ExecuteAsync(schema, "{ unknownOne unknownTwo }");
        ExecutionTestAssertions.AssertRequestError(
            multiValidation,
            new ExpectedError("Cannot query field 'unknownOne' on type 'Query'.", 1, 3),
            new ExpectedError("Cannot query field 'unknownTwo' on type 'Query'.", 1, 14));
    }

    // Sabotage 63: request cancellation inside resolver propagates OperationCanceledException.
    [Fact]
    public async Task RequestCancellationInsideResolver_PropagatesOperationCanceledException()
    {
        using CancellationTokenSource cts = new();
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("slow", ScalarTypes.String, ctx =>
                {
                    cts.Cancel();
                    ctx.CancellationToken.ThrowIfCancellationRequested();
                    return "ok";
                }))
            .Build();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GraphQLEngine().ExecuteAsync(schema, "{ slow }", cancellationToken: cts.Token));
    }

    // NoUnusedFragmentsRule (D4)
    [Fact]
    public void UnusedFragment_IsReportedWithLocation()
    {
        IReadOnlyList<GraphQLError> errors = new ValidationEngine()
            .Validate(CreateSpecSchema(), Parser.Parse("{ a } fragment Unused on Query { b }"));

        ValidationTestAssertions.AssertErrors(errors, ("Fragment 'Unused' is never used.", 1, 7));
    }

    private sealed class NoOpVisitor : HazelnutQL.Core.Validation.Interfaces.IASTVisitor;
}
