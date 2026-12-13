using System.Text.Json;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Tests.Validation;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Execution;

public class SpecExamplesAndSelfAuditTests
{
    private static Schema CreateAuditSchema()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType node = builder.Object("Node", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String));
        ObjectType user = builder.Object("User", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String)
            .Field("left", node)
            .Field("right", node));
        ObjectType article = builder.Object("Article", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("title", ScalarTypes.String));
        UnionType search = builder.Union("Search",
            v => ((IReadOnlyDictionary<string, object?>)v)["__typename"] as string == "User" ? user : article,
            user, article);

        return builder
            .Query("Query", q => q
                .Field("user", user, _ => new Dictionary<string, object?>
                {
                    ["id"] = "1",
                    ["name"] = "Alice",
                    ["left"] = new Dictionary<string, object?> { ["id"] = "L1", ["name"] = "Left" },
                    ["right"] = new Dictionary<string, object?> { ["id"] = "R1", ["name"] = "Right" }
                })
                .Field("search", search.ListOf(), _ => new object[]
                {
                    new Dictionary<string, object?> { ["__typename"] = "User", ["id"] = "1", ["name"] = "Alice" },
                    new Dictionary<string, object?> { ["__typename"] = "Article", ["id"] = "2", ["title"] = "Spec" }
                })
                .Field("echo", ScalarTypes.Int, ctx => ctx.Arguments.TryGetValue("x", out object? x) ? x : 99,
                    new ArgumentDefinition("x", ScalarTypes.Int))
                .Field("listArg", ScalarTypes.String, ctx =>
                    ctx.Arguments["items"] is IEnumerable<object?> items
                        ? string.Join(",", items.Select(i => i?.ToString() ?? "null"))
                        : "null",
                    new ArgumentDefinition("items", ScalarTypes.Int.ListOf())))
            .Build();
    }

    [Fact]
    public async Task SameFragmentSpreadInSiblingSubObjects_ExpandsInBoth()
    {
        const string query = """
            {
              user {
                left { ...NodeFields }
                right { ...NodeFields }
              }
            }
            fragment NodeFields on Node { id name }
            """;

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(CreateAuditSchema(), query);
        ExecutionTestAssertions.AssertSuccess(
            result,
            """{"user":{"left":{"id":"L1","name":"Left"},"right":{"id":"R1","name":"Right"}}}""");
    }

    [Fact]
    public async Task UndeclaredVariablesInVariablesDictionary_AreIgnoredPerSpec()
    {
        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            CreateAuditSchema(),
            "{ echo }",
            new Dictionary<string, object?> { ["extra"] = 123, ["another"] = "ignored" });

        ExecutionTestAssertions.AssertSuccess(result, """{"echo":99}""");
    }

    [Fact]
    public async Task NullableListVariable_HandlesNullEmptyAndNullItemDistinctions()
    {
        Schema schema = CreateAuditSchema();
        GraphQLEngine engine = new();

        ExecutionResult nullList = await engine.ExecuteAsync(
            schema,
            "query($xs: [Int]) { listArg(items: $xs) }",
            new Dictionary<string, object?> { ["xs"] = null });
        ExecutionTestAssertions.AssertSuccess(nullList, """{"listArg":"null"}""");

        ExecutionResult emptyList = await engine.ExecuteAsync(
            schema,
            "query($xs: [Int]) { listArg(items: $xs) }",
            new Dictionary<string, object?> { ["xs"] = Array.Empty<int>() });
        ExecutionTestAssertions.AssertSuccess(emptyList, """{"listArg":""}""");

        ExecutionResult listWithNull = await engine.ExecuteAsync(
            schema,
            "query($xs: [Int]) { listArg(items: $xs) }",
            new Dictionary<string, object?> { ["xs"] = new object?[] { 1, null, 2 } });
        ExecutionTestAssertions.AssertSuccess(listWithNull, """{"listArg":"1,null,2"}""");
    }

    [Fact]
    public async Task JsonNumberFloatForIntAndIdVariables_IsRejectedConsistently()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("i", ScalarTypes.Int, ctx => ctx.Arguments["v"], new ArgumentDefinition("v", ScalarTypes.Int))
                .Field("id", ScalarTypes.ID, ctx => ctx.Arguments["v"], new ArgumentDefinition("v", ScalarTypes.ID)))
            .Build();

        GraphQLEngine engine = new();
        JsonElement floatJson = JsonSerializer.Deserialize<JsonElement>("1.0");

        ExecutionResult intRes = await engine.ExecuteAsync(
            schema, "query($v: Int) { i(v: $v) }", new Dictionary<string, object?> { ["v"] = floatJson });
        ExecutionTestAssertions.AssertRequestError(
            intRes, new ExpectedError("Int cannot represent non-integer value: 1.0", 1, 7));

        ExecutionResult idRes = await engine.ExecuteAsync(
            schema, "query($v: ID) { id(v: $v) }", new Dictionary<string, object?> { ["v"] = floatJson });
        ExecutionTestAssertions.AssertRequestError(
            idRes, new ExpectedError("ID cannot represent value: 1.0", 1, 7));
    }

    [Fact]
    public void OverlappingFields_NestedUnionAndObjectMerging_MatchesSpec532()
    {
        Schema schema = CreateAuditSchema();

        // Valid: different field names under exclusive union parents
        ValidationTestAssertions.AssertValid(new ValidationEngine().Validate(schema, Parser.Parse("""
            {
              search {
                ... on User { label: name }
                ... on Article { label: title }
              }
            }
            """)));

        // Invalid: different types under same response key even across exclusive parents
        IReadOnlyList<GraphQLError> conflict = new ValidationEngine().Validate(schema, Parser.Parse("""
            {
              user {
                ... on User { x: id }
                ... on User { x: name }
              }
            }
            """));
        Assert.NotEmpty(conflict);
    }
}
