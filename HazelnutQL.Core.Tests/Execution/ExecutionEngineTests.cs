using System.Collections;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Execution;

public class ExecutionEngineTests
{
    private sealed class CustomOutputType(string name) : IOutputType
    {
        public string Name { get; } = name;
    }

    private sealed class MutableDictOnly(Dictionary<string, object?> inner) : IDictionary<string, object?>
    {
        public object? this[string key] { get => inner[key]; set => inner[key] = value; }
        public ICollection<string> Keys => inner.Keys;
        public ICollection<object?> Values => inner.Values;
        public int Count => inner.Count;
        public bool IsReadOnly => false;
        public void Add(string key, object? value) => inner.Add(key, value);
        public void Add(KeyValuePair<string, object?> item) => ((IDictionary<string, object?>)inner).Add(item);
        public void Clear() => inner.Clear();
        public bool Contains(KeyValuePair<string, object?> item) => ((IDictionary<string, object?>)inner).Contains(item);
        public bool ContainsKey(string key) => inner.ContainsKey(key);
        public void CopyTo(KeyValuePair<string, object?>[] array, int arrayIndex) => ((IDictionary<string, object?>)inner).CopyTo(array, arrayIndex);
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => inner.GetEnumerator();
        public bool Remove(string key) => inner.Remove(key);
        public bool Remove(KeyValuePair<string, object?> item) => ((IDictionary<string, object?>)inner).Remove(item);
        public bool TryGetValue(string key, out object? value) => inner.TryGetValue(key, out value);
        IEnumerator IEnumerable.GetEnumerator() => inner.GetEnumerator();
    }

    private sealed class GetEnumeratorThrowsEnumerable(Exception toThrow) : IEnumerable
    {
        public IEnumerator GetEnumerator() => throw toThrow;
    }

    private sealed class MoveNextThrowsEnumerable(Exception toThrow, Action onDispose) : IEnumerable
    {
        public IEnumerator GetEnumerator() => new ThrowingEnumerator(toThrow, onDispose);

        private sealed class ThrowingEnumerator(Exception toThrow, Action onDispose) : IEnumerator, IDisposable
        {
            public object Current => null!;
            public bool MoveNext() => throw toThrow;
            public void Reset() { }
            public void Dispose() => onDispose();
        }
    }

    private static JsonElement ParseJson(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    [Fact]
    public async Task GraphQLEngine_NullArgumentsAndCanceledToken_ThrowExpectedExceptions()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Build();
        GraphQLEngine engine = new();

        await Assert.ThrowsAsync<ArgumentNullException>(() => engine.ExecuteAsync(null!, "{ ping }"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => engine.ExecuteAsync(schema, null!));

        using CancellationTokenSource cts = new();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => engine.ExecuteAsync(schema, "{ ping }", cancellationToken: cts.Token));
    }

    [Fact]
    public async Task GraphQLEngine_SyntaxError_ReturnsNullDataAndSyntaxError()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Build();
        GraphQLEngine engine = new();

        ExecutionResult result = await engine.ExecuteAsync(schema, "{");

        Assert.Null(result.Data);
        GraphQLError error = Assert.Single(result.Errors);
        Assert.Contains("Syntax Error:", error.Message, StringComparison.Ordinal);
        Assert.NotEmpty(error.Locations);
    }

    [Fact]
    public async Task GraphQLEngine_OperationSelection_SelectsByNameAndRejectsMissingOrUnknownOrEmpty()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("a", ScalarTypes.Int, _ => 1)
                .Field("b", ScalarTypes.Int, _ => 2))
            .Build();
        GraphQLEngine engine = new();
        const string multiQuery = "query First { a } query Second { b }";

        ExecutionResult selected = await engine.ExecuteAsync(schema, multiQuery, operationName: "Second");
        Assert.False(selected.HasErrors);
        Assert.Equal(2, selected.Data!["b"]);

        ExecutionResult missingName = await engine.ExecuteAsync(schema, multiQuery);
        Assert.Null(missingName.Data);
        Assert.Contains(missingName.Errors, e => e.Message.Contains("Must provide operation name", StringComparison.Ordinal));

        ExecutionResult unknownName = await engine.ExecuteAsync(schema, multiQuery, operationName: "Nope");
        Assert.Null(unknownName.Data);
        Assert.Contains(unknownName.Errors, e => e.Message.Contains("Unknown operation named 'Nope'.", StringComparison.Ordinal));

        GraphQLEngine unvalidatedEngine = new(new ValidationEngine([]));
        ExecutionResult noOps = await unvalidatedEngine.ExecuteAsync(schema, "fragment F on Query { a }");
        Assert.Null(noOps.Data);
        Assert.Contains(noOps.Errors, e => e.Message.Contains("Document must contain at least one operation.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecutionEngine_NullGuardsAndCanceledToken_ThrowExpectedExceptions()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Build();
        DocumentNode doc = Parser.Parse("{ ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);
        CoercedVariables vars = CoercedVariables.Empty;
        ExecutionEngine engine = new();

        await Assert.ThrowsAsync<ArgumentNullException>(() => engine.ExecuteAsync(null!, doc, op, vars));
        await Assert.ThrowsAsync<ArgumentNullException>(() => engine.ExecuteAsync(schema, null!, op, vars));
        await Assert.ThrowsAsync<ArgumentNullException>(() => engine.ExecuteAsync(schema, doc, null!, vars));
        await Assert.ThrowsAsync<ArgumentNullException>(() => engine.ExecuteAsync(schema, doc, op, null!));

        using CancellationTokenSource cts = new();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => engine.ExecuteAsync(schema, doc, op, vars, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task ExecutionEngine_MissingMutationRoot_ReturnsErrorWithoutData()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Build();
        DocumentNode doc = Parser.Parse("mutation { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        ExecutionResult result = await new ExecutionEngine().ExecuteAsync(schema, doc, op, CoercedVariables.Empty);

        Assert.Null(result.Data);
        Assert.Contains(result.Errors, e => e.Message.Contains("Schema does not define a Mutation root type.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecutionEngine_UnvalidatedUnknownFieldAndDirectiveFormatErrors_RecordErrors()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType itemType = builder.Object("Item", t => t.Field("id", ScalarTypes.ID));
        Schema schema = builder.Query("Query", q => q
            .Field("item", itemType, _ => new object()))
            .Build();

        DocumentNode rootBadDir = Parser.Parse("{ item @skip(if: \"bad\") { id } }");
        ExecutionResult rootErr = await new ExecutionEngine().ExecuteAsync(
            schema, rootBadDir, Assert.IsType<OperationDefinitionNode>(rootBadDir.Definitions[0]), CoercedVariables.Empty);
        Assert.Null(rootErr.Data);
        Assert.Contains(rootErr.Errors, e => e.Message.Contains("Boolean cannot represent", StringComparison.Ordinal));

        DocumentNode nestedBadDir = Parser.Parse("{ item { id @include(if: \"bad\") } unknownField }");
        ExecutionResult nestedErr = await new ExecutionEngine().ExecuteAsync(
            schema, nestedBadDir, Assert.IsType<OperationDefinitionNode>(nestedBadDir.Definitions[0]), CoercedVariables.Empty);
        Assert.NotNull(nestedErr.Data);
        Assert.Null(nestedErr.Data!["item"]);
        Assert.Null(nestedErr.Data!["unknownField"]);
        Assert.Contains(nestedErr.Errors, e => e.Message.Contains("Field 'unknownField' does not exist on type 'Query'.", StringComparison.Ordinal));
        Assert.Contains(nestedErr.Errors, e => e.Message.Contains("Boolean cannot represent", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecutionEngine_DefaultResolvers_ReadReadOnlyDictMutableDictAndReturnNullForNonDict()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType itemType = builder.Object("Item", t => t
            .Field("name", ScalarTypes.String)
            .Field("missing", ScalarTypes.String));
        Schema schema = builder.Query("Query", q => q
            .Field("ro", itemType, _ => new Dictionary<string, object?> { ["name"] = "from-ro" })
            .Field("rw", itemType, _ => new MutableDictOnly(new Dictionary<string, object?> { ["name"] = "from-rw" }))
            .Field("poco", itemType, _ => new object()))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(
            schema,
            "{ ro { name missing } rw { name missing } poco { name } }");

        Assert.False(result.HasErrors);
        IReadOnlyDictionary<string, object?> ro = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data!["ro"]);
        IReadOnlyDictionary<string, object?> rw = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data!["rw"]);
        IReadOnlyDictionary<string, object?> poco = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data!["poco"]);

        Assert.Equal("from-ro", ro["name"]);
        Assert.Null(ro["missing"]);
        Assert.Equal("from-rw", rw["name"]);
        Assert.Null(rw["missing"]);
        Assert.Null(poco["name"]);
    }

    [Fact]
    public async Task ExecutionEngine_BuildArguments_AppliesFieldDefaultWhenVariableOmittedAndIgnoresUnknownAstArg()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("items", ScalarTypes.Int,
                    ctx => ctx.Arguments["limit"],
                    new ArgumentDefinition("limit", ScalarTypes.Int, 25)))
            .Build();

        DocumentNode doc = Parser.Parse("query($limit: Int) { items(limit: $limit, extra: 1) }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        ExecutionResult result = await new ExecutionEngine().ExecuteAsync(schema, doc, op, CoercedVariables.Empty);

        Assert.False(result.HasErrors);
        Assert.Equal(25, result.Data!["items"]);
    }

    [Fact]
    public async Task ExecutionEngine_ResolverThrowsAndCancellation_HandlesErrorVsCancellation()
    {
        using CancellationTokenSource cts = new();
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("nullableBoom", ScalarTypes.String, _ => throw new InvalidOperationException("NullableBoom"))
                .Field("ok", ScalarTypes.String, _ => "fine"))
            .Mutation("Mutation", m => m
                .Field("first", ScalarTypes.Int, _ => { cts.Cancel(); return 1; })
                .Field("second", ScalarTypes.Int, _ => 2))
            .Build();

        ExecutionResult queryResult = await new GraphQLEngine().ExecuteAsync(schema, "{ nullableBoom ok }");
        Assert.True(queryResult.HasErrors);
        Assert.Null(queryResult.Data!["nullableBoom"]);
        Assert.Equal("fine", queryResult.Data!["ok"]);
        Assert.Equal(["nullableBoom"], queryResult.Errors[0].Path);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new GraphQLEngine().ExecuteAsync(schema, "mutation { first second }", cancellationToken: cts.Token));
    }

    [Fact]
    public async Task ExecutionEngine_ScalarSerializationErrorsAndNullResultOnNonNull_AreHandledWithoutDuplicateErrors()
    {
        ScalarType nullOnSerialize = new("NullOut", v => v, _ => null);
        ScalarType jsonNullOnSerialize = new("JsonNullOut", v => v, _ => ParseJson("null"));
        CustomOutputType unsupportedOutput = new("CustomOut");

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("badNullableInt", ScalarTypes.Int, _ => "not-int")
                .Field("badNonNullInt", ScalarTypes.Int.NonNull(), _ => "not-int")
                .Field("nullOutNonNull", nullOnSerialize.NonNull(), _ => "x")
                .Field("jsonNullOutNonNull", jsonNullOnSerialize.NonNull(), _ => "x")
                .Field("unsupported", unsupportedOutput, _ => "x"))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult nullableRes = await engine.ExecuteAsync(schema, "{ badNullableInt }");
        Assert.Null(nullableRes.Data!["badNullableInt"]);
        Assert.Single(nullableRes.Errors);

        ExecutionResult nonNullRes = await engine.ExecuteAsync(schema, "{ badNonNullInt }");
        Assert.Null(nonNullRes.Data);
        Assert.Single(nonNullRes.Errors);

        ExecutionResult nullOutRes = await engine.ExecuteAsync(schema, "{ nullOutNonNull }");
        Assert.Null(nullOutRes.Data);
        GraphQLError nullOutError = Assert.Single(nullOutRes.Errors);
        Assert.Contains("Cannot return null for non-nullable field 'nullOutNonNull'.", nullOutError.Message, StringComparison.Ordinal);

        ExecutionResult jsonNullOutRes = await engine.ExecuteAsync(schema, "{ jsonNullOutNonNull }");
        Assert.Null(jsonNullOutRes.Data);
        GraphQLError jsonNullOutError = Assert.Single(jsonNullOutRes.Errors);
        Assert.Contains("Cannot return null for non-nullable field 'jsonNullOutNonNull'.", jsonNullOutError.Message, StringComparison.Ordinal);

        DocumentNode unsupportedDoc = Parser.Parse("{ unsupported }");
        ExecutionResult unsupportedRes = await new ExecutionEngine().ExecuteAsync(
            schema, unsupportedDoc, Assert.IsType<OperationDefinitionNode>(unsupportedDoc.Definitions[0]), CoercedVariables.Empty);
        Assert.Contains(unsupportedRes.Errors, e => e.Message.Contains("Unsupported output type 'CustomOut'.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecutionEngine_ListCompletion_HandlesJsonArraysNonEnumerablesThrowingEnumeratorsAndBubbling()
    {
        bool disposed = false;
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("jsonOk", ScalarTypes.Int.ListOf(), _ => ParseJson("[1, 2, 3]"))
                .Field("jsonNonNullFail", ScalarTypes.Int.NonNull().ListOf(), _ => ParseJson("[1, null, 3]"))
                .Field("jsonNotArray", ScalarTypes.Int.ListOf(), _ => ParseJson("123"))
                .Field("stringNotList", ScalarTypes.String.ListOf(), _ => "hello")
                .Field("getEnumThrows", ScalarTypes.Int.ListOf(), _ => new GetEnumeratorThrowsEnumerable(new InvalidOperationException("EnumStartBoom")))
                .Field("moveNextThrows", ScalarTypes.Int.ListOf(), _ => new MoveNextThrowsEnumerable(new InvalidOperationException("MoveBoom"), () => disposed = true))
                .Field("requiredListWithNullItem", ScalarTypes.Int.NonNull().ListOf().NonNull(), _ => new object?[] { 1, null }))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult ok = await engine.ExecuteAsync(schema, "{ jsonOk jsonNonNullFail jsonNotArray stringNotList getEnumThrows moveNextThrows }");
        Assert.True(ok.HasErrors);
        Assert.Equal([1, 2, 3], Assert.IsAssignableFrom<IReadOnlyList<object?>>(ok.Data!["jsonOk"]));
        Assert.Null(ok.Data!["jsonNonNullFail"]);
        Assert.Null(ok.Data!["jsonNotArray"]);
        Assert.Null(ok.Data!["stringNotList"]);
        Assert.Null(ok.Data!["getEnumThrows"]);
        Assert.Null(ok.Data!["moveNextThrows"]);
        Assert.True(disposed);
        Assert.Contains(ok.Errors, e => e.Path is ["jsonNonNullFail", 1]);
        Assert.Contains(ok.Errors, e => e.Message.Contains("Expected an enumerable value for list field 'jsonNotArray'.", StringComparison.Ordinal));
        Assert.Contains(ok.Errors, e => e.Message.Contains("Expected an enumerable value for list field 'stringNotList'.", StringComparison.Ordinal));
        Assert.Contains(ok.Errors, e => e.Message.Contains("EnumStartBoom", StringComparison.Ordinal));
        Assert.Contains(ok.Errors, e => e.Message.Contains("MoveBoom", StringComparison.Ordinal));

        ExecutionResult bubbled = await engine.ExecuteAsync(schema, "{ requiredListWithNullItem }");
        Assert.Null(bubbled.Data);
        Assert.Contains(bubbled.Errors, e => e.Path is ["requiredListWithNullItem", 1]);
    }

    [Fact]
    public async Task ExecutionEngine_ListEnumeratorOperationCanceledWhileRequestActive_RecordsExecutionError()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("cancelStart", ScalarTypes.Int.ListOf(), _ => new GetEnumeratorThrowsEnumerable(new OperationCanceledException("StartTimeout")))
                .Field("cancelMove", ScalarTypes.Int.ListOf(), _ => new MoveNextThrowsEnumerable(new OperationCanceledException("MoveTimeout"), () => { })))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult startRes = await engine.ExecuteAsync(schema, "{ cancelStart }");
        Assert.Null(startRes.Data!["cancelStart"]);
        Assert.Contains(startRes.Errors, e => e.Message == "StartTimeout" && e.Path is ["cancelStart"]);

        ExecutionResult moveRes = await engine.ExecuteAsync(schema, "{ cancelMove }");
        Assert.Null(moveRes.Data!["cancelMove"]);
        Assert.Contains(moveRes.Errors, e => e.Message == "MoveTimeout" && e.Path is ["cancelMove"]);
    }

    [Fact]
    public async Task ExecutionEngine_UnionResolveTypeErrorsAndMergedSubSelections_BehaveAsSpecified()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType userType = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID)
            .Field("name", ScalarTypes.String));
        ObjectType unregisteredType = builder.Object("Unregistered", u => u.Field("id", ScalarTypes.ID));

        UnionType union = builder.Union("Result", src => src switch
        {
            "null" => null,
            "unregistered" => unregisteredType,
            "throw" => throw new InvalidOperationException("ResolveTypeBoom"),
            "cancel" => throw new OperationCanceledException(),
            _ => userType
        }, userType);

        Schema schema = builder.Query("Query", q => q
            .Field("uNull", union, _ => "null")
            .Field("uUnreg", union, _ => "unregistered")
            .Field("uThrow", union, _ => "throw")
            .Field("uCancel", union, _ => "cancel")
            .Field("user", userType, _ => new Dictionary<string, object?> { ["id"] = "1", ["name"] = "Alice" }))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult res = await engine.ExecuteAsync(schema, """
            {
              uNull { ... on User { id } }
              uUnreg { ... on User { id } }
              uThrow { ... on User { id } }
              user { id }
              user { name }
            }
            """);

        Assert.True(res.HasErrors);
        Assert.Null(res.Data!["uNull"]);
        Assert.Null(res.Data!["uUnreg"]);
        Assert.Null(res.Data!["uThrow"]);
        Assert.Contains(res.Errors, e => e.Message.Contains("Runtime type could not be resolved for union 'Result'.", StringComparison.Ordinal));
        Assert.Contains(res.Errors, e => e.Message.Contains("ResolveTypeBoom", StringComparison.Ordinal));

        IReadOnlyDictionary<string, object?> mergedUser = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(res.Data!["user"]);
        Assert.Equal("1", mergedUser["id"]);
        Assert.Equal("Alice", mergedUser["name"]);

        ExecutionResult cancelRes = await engine.ExecuteAsync(schema, "{ uCancel { ... on User { id } } }");
        Assert.NotNull(cancelRes.Data);
        Assert.Null(cancelRes.Data["uCancel"]);
        GraphQLError cancelErr = Assert.Single(cancelRes.Errors);
        Assert.Equal(["uCancel"], cancelErr.Path!);
    }
}
