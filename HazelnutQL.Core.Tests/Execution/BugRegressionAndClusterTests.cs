using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Execution.Interfaces;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Tests.Validation;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Execution;

public class BugRegressionAndClusterTests
{
    private static Dictionary<string, object?> Dict(params (string Key, object? Value)[] entries) =>
        entries.ToDictionary(e => e.Key, e => e.Value);

    private static Schema CreateUnionSchema()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType t = builder.Object("T", o => o
            .Field("name", ScalarTypes.String)
            .Field("other", ScalarTypes.String));
        ObjectType user = builder.Object("User", o => o.Field("x", t));
        ObjectType article = builder.Object("Article", o => o.Field("x", t));
        UnionType search = builder.Union("SearchResult",
            v => (string)((IReadOnlyDictionary<string, object?>)v)["kind"]! == "User" ? user : article,
            user, article);
        return builder.Query("Query", q => q
            .Field("search", search.ListOf(), _ => new List<object?>
            {
                Dict(("kind", "User"), ("x", Dict(("name", "n1"), ("other", "o1")))),
                Dict(("kind", "Article"), ("x", Dict(("name", "n2"), ("other", "o2"))))
            }))
            .Build();
    }

    [Theory]
    [InlineData("{ search { ... on User { x { f: name } } ... on Article { x { f: other } } } }",
        """{"search":[{"x":{"f":"n1"}},{"x":{"f":"o2"}}]}""")]
    [InlineData("{ search { ... on User { x { name } } ... on Article { x { name: other } } } }",
        """{"search":[{"x":{"name":"n1"}},{"x":{"name":"o2"}}]}""")]
    public async Task SubfieldsUnderMutuallyExclusiveParents_ValidateAndExecute(string query, string expectedData)
    {
        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(CreateUnionSchema(), query);
        ExecutionTestAssertions.AssertSuccess(result, expectedData);
    }

    [Fact]
    public void OverlappingFields_ComparedUnderExclusiveParentsFirst_StillReportsNonExclusiveConflict()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType t = builder.Object("T", o => o
            .Field("name", ScalarTypes.String)
            .Field("other", ScalarTypes.String));
        ObjectType user = builder.Object("User", o => o.Field("x", t));
        ObjectType article = builder.Object("Article", o => o.Field("x", t));
        UnionType search = builder.Union("SearchResult", _ => user, user, article);
        Schema schema = builder.Query("Query", q => q
            .Field("search", search)
            .Field("u", user))
            .Build();

        const string query = """
            {
              search {
                ... on User { x { ...F1 } }
                ... on Article { x { ...F2 } }
              }
              u {
                x { ...F1 }
                x { ...F2 }
              }
            }
            fragment F1 on T { f: name }
            fragment F2 on T { f: other }
            """;

        IReadOnlyList<GraphQLError> errors = new ValidationEngine().Validate(schema, Parser.Parse(query));
        GraphQLError error = Assert.Single(errors);
        Assert.Contains("Fields 'f' conflict because 'name' and 'other' are different fields.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(256, true)]
    [InlineData(257, false)]
    [InlineData(300, false)]
    public async Task FragmentChain_RespectsExpandedDepthLimitBoundary(int fragmentCount, bool shouldSucceed)
    {
        StringBuilder query = new("{ ...F1 }\n");
        for (int i = 1; i < fragmentCount; i++)
        {
            query.Append(CultureInfo.InvariantCulture, $"fragment F{i} on Query {{ ...F{i + 1} }}\n");
        }

        query.Append(CultureInfo.InvariantCulture, $"fragment F{fragmentCount} on Query {{ ok }}\n");

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ok", ScalarTypes.String, _ => "ok"))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, query.ToString());

        if (shouldSucceed)
        {
            ExecutionTestAssertions.AssertSuccess(result, """{"ok":"ok"}""");
        }
        else
        {
            Assert.Null(result.Data);
            GraphQLError error = Assert.Single(result.Errors);
            Assert.Equal("Query exceeds maximum expanded selection depth of 256.", error.Message);
        }
    }

    [Fact]
    public async Task NestedListsInSchema_ExceedingExpandedDepthLimit_ReturnsErrorResultWithoutThrowing()
    {
        ObjectType query = new("Query");
        query.AddField(new FieldDefinition("ok", ScalarTypes.String, _ => ValueTask.FromResult<object?>("ok")));

        IGraphQLType nestedQueryType = query;
        for (int i = 0; i < 8; i++)
        {
            nestedQueryType = nestedQueryType.ListOf();
        }

        query.AddField(new FieldDefinition("lists", nestedQueryType, _ => ValueTask.FromResult<object?>(null)));
        Schema schema = new(query);

        StringBuilder sb = new();
        for (int i = 0; i < 40; i++)
        {
            sb.Append("{ lists ");
        }

        sb.Append("{ ok }");
        for (int i = 0; i < 40; i++)
        {
            sb.Append(" }");
        }

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, sb.ToString());

        Assert.Null(result.Data);
        GraphQLError error = Assert.Single(result.Errors);
        Assert.Equal("Query exceeds maximum expanded selection depth of 256.", error.Message);
    }

    [Fact]
    public async Task VeryDeepFragmentChain_20000Fragments_ReturnsSingleDepthErrorWithoutStackOverflow()
    {
        StringBuilder query = new("{ ...F1 }\n");
        for (int i = 1; i < 20_000; i++)
        {
            query.Append(CultureInfo.InvariantCulture, $"fragment F{i} on Query {{ ...F{i + 1} }}\n");
        }

        query.Append("fragment F20000 on Query { ok }\n");

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ok", ScalarTypes.String, _ => "ok"))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, query.ToString());

        Assert.Null(result.Data);
        GraphQLError error = Assert.Single(result.Errors);
        Assert.Equal("Query exceeds maximum expanded selection depth of 256.", error.Message);
    }

    [Fact]
    public async Task FragmentReusedUnderHighSpreadThenHighPath_RejectsInValidationWithoutCallingResolvers()
    {
        int resolverCalls = 0;
        ObjectType query = new("Query");
        query.AddField(new FieldDefinition("d", ScalarTypes.String, _ => { resolverCalls++; return ValueTask.FromResult<object?>("leaf"); }));
        query.AddField(new FieldDefinition("self", query, _ => { resolverCalls++; return ValueTask.FromResult<object?>(new object()); }));
        Schema schema = new(query);

        const string document = """
            {
              ...S1
              ...P1
            }
            fragment S1 on Query { ...S2 }
            fragment S2 on Query { ...S3 }
            fragment S3 on Query { ...S4 }
            fragment S4 on Query { ...S5 }
            fragment S5 on Query { ...S6 }
            fragment S6 on Query { ...S7 }
            fragment S7 on Query { ...F }
            fragment P1 on Query { self { self { ...P2 } } }
            fragment P2 on Query { self { self { ...P3 } } }
            fragment P3 on Query { self { self { ...F } } }
            fragment F on Query {
              self { self { self { d } } }
            }
            """;

        GraphQLEngine engine = new(limits: new ExecutionLimits(maxExpandedDepth: 8));
        ExecutionResult result = await engine.ExecuteAsync(schema, document);

        Assert.Null(result.Data);
        Assert.Equal(0, resolverCalls);
        GraphQLError error = Assert.Single(result.Errors);
        Assert.Equal("Query exceeds maximum expanded selection depth of 8.", error.Message);
    }

    [Fact]
    public async Task DiamondFragmentDag_ValidWithinLimit_ValidatesInLinearTime()
    {
        ObjectType query = new("Query");
        query.AddField(new FieldDefinition("ok", ScalarTypes.String, _ => ValueTask.FromResult<object?>("ok")));
        query.AddField(new FieldDefinition("next", query, _ => ValueTask.FromResult<object?>(new Dictionary<string, object?> { ["ok"] = "ok" })));
        Schema schema = new(query);

        const int levels = 35;
        StringBuilder document = new("{ ...F0 }\n");
        for (int i = 0; i < levels; i++)
        {
            document.Append(CultureInfo.InvariantCulture, $"fragment F{i} on Query {{ ...F{i + 1} next {{ ...F{i + 1} }} }}\n");
        }

        document.Append(CultureInfo.InvariantCulture, $"fragment F{levels} on Query {{ ok }}\n");

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, document.ToString())
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(result.HasErrors);
        Assert.NotNull(result.Data);
        Assert.Equal("ok", result.Data["ok"]);
    }

    [Fact]
    public async Task DirectiveWithExplicitNullVariable_ReportsErrorAtIfArgumentLocation()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ok", ScalarTypes.String, _ => "ok"))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            schema,
            "query($flag: Boolean = true) { ok @skip(if: $flag) }",
            new Dictionary<string, object?> { ["flag"] = null });

        ExecutionTestAssertions.AssertRequestError(
            result,
            new ExpectedError("Expected non-null value for '@skip(if:)' of type 'Boolean!'.", 1, 45));
    }

    [Fact]
    public async Task VariableUsedAtBottomOf128FragmentChain_IsTrackedAsUsed()
    {
        ObjectType query = new("Query");
        query.AddField(new FieldDefinition("hello", ScalarTypes.String, _ => ValueTask.FromResult<object?>("hi")));
        query.AddField(new FieldDefinition("self", query, _ => ValueTask.FromResult<object?>(new object())));
        Schema schema = new(query);

        StringBuilder document = new("query($v: Boolean!) { ...F0 }\n");
        for (int i = 0; i < 128; i++)
        {
            document.Append(CultureInfo.InvariantCulture, $"fragment F{i} on Query {{ self {{ ...F{i + 1} }} }}\n");
        }

        document.Append("fragment F128 on Query { hello @skip(if: $v) }\n");

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            schema,
            document.ToString(),
            new Dictionary<string, object?> { ["v"] = false });

        string expectedData = string.Concat(Enumerable.Repeat("{\"self\":", 128))
            + """{"hello":"hi"}"""
            + new string('}', 128);
        ExecutionTestAssertions.AssertSuccess(result, expectedData);
    }

    [Theory]
    [InlineData("resolver", "format")]
    [InlineData("resolver", "invalid")]
    [InlineData("resolver", "overflow")]
    [InlineData("resolver", "blank")]
    [InlineData("resolver", "timeout")]
    [InlineData("ResolveType", "format")]
    [InlineData("ResolveType", "invalid")]
    [InlineData("ResolveType", "overflow")]
    [InlineData("ResolveType", "blank")]
    [InlineData("ResolveType", "timeout")]
    [InlineData("scalar serialize", "format")]
    [InlineData("scalar serialize", "invalid")]
    [InlineData("scalar serialize", "overflow")]
    [InlineData("scalar serialize", "blank")]
    [InlineData("scalar serialize", "timeout")]
    [InlineData("list enumerator", "format")]
    [InlineData("list enumerator", "invalid")]
    [InlineData("list enumerator", "overflow")]
    [InlineData("list enumerator", "blank")]
    [InlineData("list enumerator", "timeout")]
    public async Task UserCodeFaultsDuringExecution_BecomeExecutionErrorsWithoutThrowing(string source, string exceptionKind)
    {
        Exception CreateException() => exceptionKind switch
        {
            "format" => new FormatException("Bad format"),
            "invalid" => new InvalidOperationException("Invalid state"),
            "overflow" => new OverflowException("Numeric overflow"),
            "blank" => new InvalidOperationException("   "),
            _ => new TaskCanceledException("HttpClient timeout")
        };

        string expectedMessage = exceptionKind == "blank"
            ? "Unexpected execution error (InvalidOperationException)."
            : CreateException().Message;

        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType forecast = builder.Object("Forecast", t => t.Field("text", ScalarTypes.String));
        UnionType weather = builder.Union("Weather", _ => throw CreateException(), forecast);
        ScalarType temperature = new("Temperature", v => v, _ => throw CreateException());

        string query = source == "ResolveType"
            ? "{ weather { ... on Forecast { text } } ok }"
            : "{ weather ok }";

        Schema schema = builder
            .Query("Query", q => (source switch
            {
                "resolver" => q.Field("weather", ScalarTypes.String,
                    (Func<IResolveFieldContext, object?>)(_ => throw CreateException())),
                "list enumerator" => q.Field("weather", ScalarTypes.Int.ListOf(),
                    _ => ListThatThrows(CreateException)),
                "ResolveType" => q.Field("weather", weather, _ => "sunny"),
                _ => q.Field("weather", temperature, _ => 21)
            })
            .Field("ok", ScalarTypes.String, _ => "ok"))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, query);

        ExecutionTestAssertions.AssertResult(
            result,
            """{"weather":null,"ok":"ok"}""",
            new ExpectedError(expectedMessage, 1, 3, ["weather"]));
    }

    [Theory]
    [InlineData("format", false, 13)]
    [InlineData("invalid", false, 13)]
    [InlineData("overflow", false, 13)]
    [InlineData("argument", false, 13)]
    [InlineData("blank", false, 13)]
    [InlineData("format", true, 7)]
    [InlineData("invalid", true, 7)]
    [InlineData("overflow", true, 7)]
    [InlineData("argument", true, 7)]
    [InlineData("blank", true, 7)]
    public async Task CustomScalarParseFaults_BecomeRequestErrorsWithoutThrowing(
        string exceptionKind,
        bool asVariable,
        int expectedColumn)
    {
        Exception CreateException() => exceptionKind switch
        {
            "format" => new FormatException("Bad scalar format"),
            "invalid" => new InvalidOperationException("Bad scalar state"),
            "overflow" => new OverflowException("Value too large"),
            "argument" => new ArgumentException("Bad scalar arg"),
            _ => new InvalidOperationException("")
        };

        string expectedMessage = exceptionKind == "blank"
            ? "Unexpected execution error (InvalidOperationException)."
            : CreateException().Message;

        ScalarType custom = new("CustomId",
            parseValue: _ => throw CreateException(),
            serialize: v => v);

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("order", ScalarTypes.String, ctx => $"order {ctx.Arguments["id"]}",
                    new ArgumentDefinition("id", custom)))
            .Build();

        string query = asVariable
            ? "query($id: CustomId) { order(id: $id) }"
            : """{ order(id: "x") }""";
        Dictionary<string, object?>? variables = asVariable
            ? new Dictionary<string, object?> { ["id"] = "x" }
            : null;

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, query, variables);

        ExecutionTestAssertions.AssertRequestError(result, new ExpectedError(expectedMessage, 1, expectedColumn));
    }

    [Fact]
    public async Task ObjectListFieldResolvedToDictionaryOrHashtable_RaisesExecutionError()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType item = builder.Object("Item", t => t.Field("name", ScalarTypes.String));
        Schema schema = builder
            .Query("Query", q => q
                .Field("dictItems", item.ListOf(), _ => new Dictionary<string, object?> { ["name"] = "x" })
                .Field("hashItems", item.ListOf(), _ => new Hashtable { ["name"] = "x" }))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            schema,
            "{ dictItems { name } hashItems { name } }");

        ExecutionTestAssertions.AssertResult(
            result,
            """{"dictItems":null,"hashItems":null}""",
            new ExpectedError("Expected an enumerable value for list field 'dictItems'.", 1, 3, ["dictItems"]),
            new ExpectedError("Expected an enumerable value for list field 'hashItems'.", 1, 22, ["hashItems"]));
    }

    [Fact]
    public void OutOfRangeIntAndFloatLiterals_ReportExactCauseAndValue()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("takeInt", ScalarTypes.Int, arguments: [new ArgumentDefinition("n", ScalarTypes.Int)])
                .Field("takeFloat", ScalarTypes.Float, arguments: [new ArgumentDefinition("f", ScalarTypes.Float)]))
            .Build();

        IReadOnlyList<GraphQLError> intErrors = new ValidationEngine()
            .Validate(schema, Parser.Parse("{ takeInt(n: 99999999999999) }"));
        ValidationTestAssertions.AssertErrors(
            intErrors,
            ("Int cannot represent non 32-bit signed integer value: 99999999999999", 1, 14));

        IReadOnlyList<GraphQLError> floatErrors = new ValidationEngine()
            .Validate(schema, Parser.Parse("{ takeFloat(f: 1e400) }"));
        ValidationTestAssertions.AssertErrors(
            floatErrors,
            ("Float cannot represent non-finite value: 1e400", 1, 16));
    }

    [Fact]
    public async Task VariableWith32NonNullListLevels_PassesValidationAndCoercion()
    {
        const int levels = 32;
        IGraphQLType type = ScalarTypes.Int.NonNull();
        for (int i = 0; i < levels; i++)
        {
            type = type.ListOf().NonNull();
        }

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("f", ScalarTypes.String, _ => "ok", new ArgumentDefinition("a", type)))
            .Build();
        string typeText = new string('[', levels) + "Int!" + string.Concat(Enumerable.Repeat("]!", levels));
        string value = new string('[', levels) + "1" + new string(']', levels);
        Dictionary<string, object?> variables = new() { ["v"] = JsonSerializer.Deserialize<JsonElement>(value) };

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, $"query($v: {typeText}) {{ f(a: $v) }}", variables);
        ExecutionTestAssertions.AssertSuccess(result, """{"f":"ok"}""");
    }

    [Fact]
    public async Task OverlappingFieldsBudget_BoundsWorkAndScalesPredictably()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType node = builder.Object("Node", t =>
        {
            for (int i = 0; i < 20; i++)
            {
                t.Field($"f{i}", ScalarTypes.String);
            }
        });
        Schema schema = builder.Query("Query", q => q.Field("node", node)).Build();

        string fragmentFields = string.Join(" ", Enumerable.Range(0, 20).Select(i => $"f{i}"));
        string BuildDoc(int copies) =>
            "{ " + string.Join(" ", Enumerable.Repeat("node { ...F }", copies)) + $" }} fragment F on Node {{ {fragmentFields} }}";

        DocumentNode smallDoc = Parser.Parse(BuildDoc(10));
        DocumentNode doubledDoc = Parser.Parse(BuildDoc(20));

        ValidationContext smallCtx = new(schema, smallDoc);
        new OverlappingFieldsCanBeMergedRule().Validate(smallCtx);
        Assert.Empty(smallCtx.Errors);

        ValidationContext doubledCtx = new(schema, doubledDoc);
        new OverlappingFieldsCanBeMergedRule().Validate(doubledCtx);
        Assert.Empty(doubledCtx.Errors);
        Assert.True(doubledCtx.LastValidationWorkCount > smallCtx.LastValidationWorkCount);

        // Boundary check with explicit budget:
        ValidationContext tightFailCtx = new(schema, doubledDoc, new ExecutionLimits(maxValidationWork: smallCtx.LastValidationWorkCount));
        new OverlappingFieldsCanBeMergedRule().Validate(tightFailCtx);
        GraphQLError abortErr = Assert.Single(tightFailCtx.Errors);
        Assert.Equal("Validation aborted: query exceeds maximum validation complexity budget.", abortErr.Message);

        // Large document (3,200 copies, 50 fields) aborts cleanly under default budget via GraphQLEngine:
        ObjectType bigNode = SchemaBuilder.Create().Object("BigNode", t =>
        {
            for (int i = 0; i < 50; i++)
            {
                t.Field($"f{i}", ScalarTypes.String);
            }
        });
        Schema bigSchema = SchemaBuilder.Create().Query("Query", q => q.Field("node", bigNode)).Build();
        string bigFrag = string.Join(" ", Enumerable.Range(0, 50).Select(i => $"f{i}"));
        string bigQuery = "{ " + string.Join(" ", Enumerable.Repeat("node { ...F }", 3_200)) + $" }} fragment F on BigNode {{ {bigFrag} }}";

        ExecutionResult bigResult = await new GraphQLEngine().ExecuteAsync(bigSchema, bigQuery);
        Assert.Null(bigResult.Data);
        GraphQLError bigErr = Assert.Single(bigResult.Errors);
        Assert.Equal("Validation aborted: query exceeds maximum validation complexity budget.", bigErr.Message);
    }

    [Theory]
    [InlineData("Int", "ten")]
    [InlineData("Float", "not-a-float")]
    [InlineData("Boolean", "not-a-bool")]
    [InlineData("String", 123)]
    [InlineData("ID!", null)]
    [InlineData("[Int!]", new object?[] { 1, null })]
    public void InvalidArgumentDefaultInSchema_ThrowsInvalidOperationNamingArgument(string typeKey, object? defaultValue)
    {
        IGraphQLType type = typeKey switch
        {
            "Int" => ScalarTypes.Int,
            "Float" => ScalarTypes.Float,
            "Boolean" => ScalarTypes.Boolean,
            "String" => ScalarTypes.String,
            "ID!" => ScalarTypes.ID.NonNull(),
            _ => ScalarTypes.Int.NonNull().ListOf()
        };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("items", ScalarTypes.String, _ => "ok", new ArgumentDefinition("limit", type, defaultValue)))
            .Build());

        Assert.Contains("'limit'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CustomScalarFromVariable_IsCoercedOnceAndValidatedAtUseSite()
    {
        ScalarType date = new("Date",
            parseValue: v => v is string s
                ? DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                : throw new FormatException($"Date cannot represent a value of type {v.GetType().Name}."),
            serialize: v => ((DateOnly)v).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("nextDay", date, ctx => ((DateOnly)ctx.Arguments["d"]!).AddDays(1),
                    new ArgumentDefinition("d", date))
                .Field("reqDay", date, ctx => ((DateOnly)ctx.Arguments["d"]!).AddDays(1),
                    new ArgumentDefinition("d", date.NonNull())))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult literalOk = await engine.ExecuteAsync(schema, """{ nextDay(d: "2026-12-06") }""");
        ExecutionTestAssertions.AssertSuccess(literalOk, """{"nextDay":"2026-12-07"}""");

        ExecutionResult varOk = await engine.ExecuteAsync(schema,
            "query($d: Date) { nextDay(d: $d) }",
            new Dictionary<string, object?> { ["d"] = "2026-12-06" });
        ExecutionTestAssertions.AssertSuccess(varOk, """{"nextDay":"2026-12-07"}""");

        ExecutionResult explicitNullForReq = await engine.ExecuteAsync(schema,
            "query($d: Date = \"2026-12-06\") { reqDay(d: $d) }",
            new Dictionary<string, object?> { ["d"] = null });
        ExecutionTestAssertions.AssertResult(
            explicitNullForReq,
            """{"reqDay":null}""",
            new ExpectedError("Expected non-null value for 'd' of type 'Date!'.", 1, 34, ["reqDay"]));
    }

    [Fact]
    public void NonScalarInputTypeOnArgument_IsRejectedWhenSchemaIsBuilt()
    {
        ObjectType nonInput = new("Color");

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("paint", ScalarTypes.String, ctx => $"painted {ctx.Arguments["c"]}",
                    new ArgumentDefinition("c", nonInput)))
            .Build());

        Assert.Contains("'c'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task JsonElementObjectFromResolver_IsReadByDefaultResolverIncludingNestedObjectsAndArrays()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType tag = builder.Object("Tag", t => t.Field("label", ScalarTypes.String));
        ObjectType user = builder.Object("User", t => t
            .Field("name", ScalarTypes.String)
            .Field("missing", ScalarTypes.String)
            .Field("tags", tag.ListOf()));
        Schema schema = builder
            .Query("Query", q => q
                .Field("user", user, _ => JsonSerializer.Deserialize<JsonElement>(
                    """{"name": "Ann", "tags": [{"label": "core"}, {"label": "dev"}]}""")))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            schema,
            "{ user { name missing tags { label } } }");

        ExecutionTestAssertions.AssertSuccess(
            result,
            """{"user":{"name":"Ann","missing":null,"tags":[{"label":"core"},{"label":"dev"}]}}""");
    }

    [Fact]
    public async Task ValidationContext_Walk_MatchesExpandedDepthUnits_AllowsValidDepthWithinCustomLimit()
    {
        ObjectType node = new("Node");
        node.AddField(new FieldDefinition("value", ScalarTypes.String, _ => ValueTask.FromResult<object?>("ok")));
        node.AddField(new FieldDefinition("next", node, _ => ValueTask.FromResult<object?>(new object())));
        ObjectType query = new("Query");
        query.AddField(new FieldDefinition("root", node, _ => ValueTask.FromResult<object?>(new object())));
        Schema schema = new(query);

        // 6 field nesting steps: root -> next(1) -> next(2) -> next(3) -> next(4) -> next(5) -> value (leaf, path depth = 6).
        const string validDepthSix = "{ root { next { next { next { next { next { value } } } } } } }";
        GraphQLEngine engine = new(limits: new ExecutionLimits(maxExpandedDepth: 6));

        ExecutionResult okResult = await engine.ExecuteAsync(schema, validDepthSix);
        ExecutionTestAssertions.AssertSuccess(okResult, """{"root":{"next":{"next":{"next":{"next":{"next":{"value":"ok"}}}}}}}""");

        const string tooDeepSeven = "{ root { next { next { next { next { next { next { value } } } } } } } }";
        ExecutionResult failResult = await engine.ExecuteAsync(schema, tooDeepSeven);
        Assert.Null(failResult.Data);
        GraphQLError err = Assert.Single(failResult.Errors);
        Assert.Equal("Query exceeds maximum expanded selection depth of 6.", err.Message);
    }

    [Fact]
    public void OverlappingFieldsCanBeMerged_MultipleDeepArgumentConflictsExceedingMaxValueDepth_AbortsWithSingleError()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("a", ScalarTypes.String, arguments: [new ArgumentDefinition("x", ScalarTypes.String)])
                .Field("b", ScalarTypes.String, arguments: [new ArgumentDefinition("x", ScalarTypes.String)]))
            .Build();

        DocumentNode doc = Parser.Parse("""
            {
              a(x: [[1]])
              a(x: [[1]])
              b(x: [[2]])
              b(x: [[2]])
            }
            """);

        ValidationContext context = new(schema, doc, new ExecutionLimits(maxValueDepth: 1));
        new OverlappingFieldsCanBeMergedRule().Validate(context);

        GraphQLError error = Assert.Single(context.Errors);
        Assert.Equal("Value exceeds maximum nesting depth of 1.", error.Message);
    }

    [Fact]
    public void ExpandedDepthValidator_UnusedFragmentInlineChainAndBacktracking_ReportsExactLocations()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ok", ScalarTypes.String))
            .Build();

        // 1. Unused/standalone fragment exceeding limit.
        DocumentNode unusedFragDoc = Parser.Parse("""
            { ok }
            fragment DeepUnused on Query {
              ... on Query {
                ... on Query {
                  ... on Query { ok }
                }
              }
            }
            """);
        IReadOnlyList<GraphQLError> unusedErrors = new ValidationEngine().Validate(
            schema,
            unusedFragDoc,
            new ExecutionLimits(maxExpandedDepth: 2));
        ValidationTestAssertions.AssertErrors(
            unusedErrors,
            ("Query exceeds maximum expanded selection depth of 2.", 5, 7));

        // 2. Backtracking: first branch is within limit (depth 1), second branch exceeds limit (depth 3).
        DocumentNode backtrackDoc = Parser.Parse("""
            {
              ... on Query { ok }
              ... on Query {
                ... on Query {
                  ... on Query { ok }
                }
              }
            }
            """);
        IReadOnlyList<GraphQLError> backtrackErrors = new ValidationEngine().Validate(
            schema,
            backtrackDoc,
            new ExecutionLimits(maxExpandedDepth: 2));
        ValidationTestAssertions.AssertErrors(
            backtrackErrors,
            ("Query exceeds maximum expanded selection depth of 2.", 5, 7));
    }

    [Fact]
    public async Task GraphQLEngine_EmptyOperationName_ReportsUnknownOperationError()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String, _ => "pong"))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, "query Ping { ping }", operationName: "");

        Assert.Null(result.Data);
        GraphQLError error = Assert.Single(result.Errors);
        Assert.Equal("Unknown operation named ''.", error.Message);
    }

    [Fact]
    public async Task VariableAtExactMaxValueDepth_MatchesLiteralAndSucceeds()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field(
                "sum",
                ScalarTypes.Int,
                ctx => ((IReadOnlyList<object?>)ctx.Arguments["nums"]!).Sum(v => (int)v!),
                new ArgumentDefinition("nums", ScalarTypes.Int.ListOf())))
            .Build();

        GraphQLEngine engine = new(limits: new ExecutionLimits(maxValueDepth: 1));
        ExecutionResult literalResult = await engine.ExecuteAsync(schema, "{ sum(nums: [1, 2]) }");
        ExecutionTestAssertions.AssertSuccess(literalResult, """{"sum":3}""");

        ExecutionResult variableResult = await engine.ExecuteAsync(
            schema,
            "query($x: [Int]) { sum(nums: $x) }",
            new Dictionary<string, object?> { ["x"] = new object?[] { 1, 2 } });
        ExecutionTestAssertions.AssertSuccess(variableResult, """{"sum":3}""");
    }

    [Fact]
    public async Task ListEnumeratorDisposeAndDisposedJsonElement_AreCapturedAsExecutionErrors()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("badDispose", ScalarTypes.Int.ListOf(), _ => ListWhoseDisposeThrows())
                .Field("badDisposeNonNull", ScalarTypes.Int.ListOf().NonNull(), _ => ListWhoseDisposeThrows())
                .Field("disposedJson", ScalarTypes.Int.ListOf(), _ => CreateDisposedJsonArray()))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult disposeResult = await engine.ExecuteAsync(schema, "{ badDispose }");
        Assert.NotNull(disposeResult.Data);
        Assert.Null(disposeResult.Data["badDispose"]);
        GraphQLError disposeError = Assert.Single(disposeResult.Errors);
        Assert.Equal("dispose failed", disposeError.Message);

        ExecutionResult nonNullDisposeResult = await engine.ExecuteAsync(schema, "{ badDisposeNonNull }");
        Assert.Null(nonNullDisposeResult.Data);
        GraphQLError nonNullDisposeError = Assert.Single(nonNullDisposeResult.Errors);
        Assert.Equal("dispose failed", nonNullDisposeError.Message);

        ExecutionResult disposedJsonResult = await engine.ExecuteAsync(schema, "{ disposedJson }");
        Assert.NotNull(disposedJsonResult.Data);
        Assert.Null(disposedJsonResult.Data["disposedJson"]);
        Assert.Single(disposedJsonResult.Errors);
    }

    [Fact]
    public async Task ValidationContextWalk_InlineFragmentsBeforeField_MatchesExpandedDepthSemantics()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType user = builder.Object("User", o => o.Field("id", ScalarTypes.ID));
        Schema schema = builder.Query("Query", q => q
            .Field("user", user, _ => Dict(("id", "1"))))
            .Build();

        const string query = """
            query {
              ... {
                ... {
                  user { id }
                }
              }
            }
            """;

        GraphQLEngine engine = new(limits: new ExecutionLimits(maxExpandedDepth: 2));
        ExecutionResult result = await engine.ExecuteAsync(schema, query);
        ExecutionTestAssertions.AssertSuccess(result, """{"user":{"id":"1"}}""");
    }

    [Fact]
    public void MaxValueDepthExceeded_InWideList_AbortsWithSingleError()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field(
                "f",
                ScalarTypes.String,
                _ => "ok",
                new ArgumentDefinition("a", ScalarTypes.Int.ListOf().ListOf().ListOf())))
            .Build();

        DocumentNode doc = Parser.Parse("query { f(a: [[[1, 2, 3, 4, 5]]]) }");
        IReadOnlyList<GraphQLError> errors = new ValidationEngine().Validate(
            schema,
            doc,
            new ExecutionLimits(maxValueDepth: 2));

        GraphQLError error = Assert.Single(errors);
        Assert.Equal("Value exceeds maximum nesting depth of 2.", error.Message);
    }

    [Fact]
    public void OverlappingFields_LargeListArguments_ConsumeValidationWorkBudget()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field(
                "f",
                ScalarTypes.String,
                _ => "ok",
                new ArgumentDefinition("a", ScalarTypes.Int.ListOf())))
            .Build();

        string listLiteral = "[" + string.Join(", ", Enumerable.Repeat("1", 50)) + "]";
        string query = $$"""
            {
              f(a: {{listLiteral}})
              f(a: {{listLiteral}})
            }
            """;
        DocumentNode doc = Parser.Parse(query);

        ValidationContext tightCtx = new(schema, doc, new ExecutionLimits(maxValidationWork: 20));
        new OverlappingFieldsCanBeMergedRule().Validate(tightCtx);

        GraphQLError error = Assert.Single(tightCtx.Errors);
        Assert.Contains("maximum validation complexity budget", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaResolveType_DeeplyNestedNonNullTypeNodes_ReturnsNullWithoutStackOverflow()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ok", ScalarTypes.String))
            .Build();

        TypeNode deepNonNull = new NamedTypeNode
        {
            Location = default,
            Name = "Int"
        };

        for (int i = 0; i < 20_000; i++)
        {
            deepNonNull = new NonNullTypeNode
            {
                Location = default,
                InnerType = deepNonNull
            };
        }

        Assert.Null(schema.ResolveType(deepNonNull));
    }

    private static IEnumerable<int> ListThatThrows(Func<Exception> exceptionFactory)
    {
        yield return 1;
        throw exceptionFactory();
    }

    private static IEnumerable<int> ListWhoseDisposeThrows() => new ThrowingDisposeEnumerable();

    private sealed class ThrowingDisposeEnumerable : IEnumerable<int>
    {
        public IEnumerator<int> GetEnumerator() => new ThrowingDisposeEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ThrowingDisposeEnumerator : IEnumerator<int>
    {
        private bool _moved;

        public int Current => 1;
        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            if (_moved)
            {
                return false;
            }

            _moved = true;
            return true;
        }

        public void Reset() => _moved = false;

        public void Dispose() => throw new InvalidOperationException("dispose failed");
    }

    private static JsonElement CreateDisposedJsonArray()
    {
        JsonElement element;
        using (JsonDocument doc = JsonDocument.Parse("[1, 2]"))
        {
            element = doc.RootElement;
        }

        return element;
    }
}
