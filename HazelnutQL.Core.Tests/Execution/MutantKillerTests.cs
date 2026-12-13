using System.Collections.Concurrent;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.Tests.Validation;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Execution;

public class MutantKillerTests
{
    private sealed class AlwaysFailRule : IValidationRule
    {
        public void Validate(ValidationContext context) =>
            context.ReportError("Custom rule failed.", context.Document.Location);
    }

    private sealed class SingleThreadSyncContext : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public void RunOnCurrentThread(Func<Task> action)
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            using CancellationTokenSource deadlockGuard = new(TimeSpan.FromSeconds(2));
            try
            {
                Task task = action();
                task.ContinueWith(_ => _queue.CompleteAdding(), TaskScheduler.Default);

                foreach ((SendOrPostCallback callback, object? state) in _queue.GetConsumingEnumerable(deadlockGuard.Token))
                {
                    callback(state);
                }

                task.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (deadlockGuard.IsCancellationRequested)
            {
                throw new TimeoutException("SynchronizationContext deadlock detected (missing ConfigureAwait(false)).");
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }

    [Fact]
    public async Task ProvidedArgument_IsNotReplacedBySchemaDefault()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("echo", ScalarTypes.Int, ctx => ctx.Arguments["a"],
                    new ArgumentDefinition("a", ScalarTypes.Int, 1)))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, "{ echo(a: 5) }");
        ExecutionTestAssertions.AssertSuccess(result, """{"echo":5}""");
    }

    [Fact]
    public void CoerceRuntimeValue_UndefinedAndNullJsonElement_ReturnNull()
    {
        JsonElement undefinedJson = default;
        JsonElement nullJson = JsonSerializer.Deserialize<JsonElement>("null");

        Assert.Null(ValueCoercer.CoerceRuntimeValue(ScalarTypes.Int, undefinedJson, "u"));
        Assert.Null(ValueCoercer.CoerceRuntimeValue(ScalarTypes.Int, nullJson, "n"));
        Assert.Throws<FormatException>(() => ValueCoercer.CoerceRuntimeValue(ScalarTypes.Int.NonNull(), undefinedJson, "u"));
        Assert.Throws<FormatException>(() => ValueCoercer.CoerceRuntimeValue(ScalarTypes.Int.NonNull(), nullJson, "n"));
    }

    [Theory]
    [InlineData("{ a @skip(if: true) @skip(if: false) }", "The directive '@skip' can only be used once at this location.", 1, 21)]
    [InlineData("{ ... on Query @include(if: true) @include(if: false) { a } }", "The directive '@include' can only be used once at this location.", 1, 35)]
    [InlineData("{ ...F @skip(if: true) @skip(if: false) } fragment F on Query { a }", "The directive '@skip' can only be used once at this location.", 1, 24)]
    [InlineData("query @skip(if: true) @skip(if: false) { a }", "Directive '@skip' may not be used on Query.", 1, 7)]
    public void DuplicateDirectives_OnEachLocation_AreReported(string query, string firstMsg, int line, int col)
    {
        Schema schema = SchemaBuilder.Create().Query("Query", q => q.Field("a", ScalarTypes.String)).Build();
        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new KnownTypeNamesRule()])
            .Validate(schema, Parser.Parse(query));

        Assert.Contains(errors, e =>
            e.Message == firstMsg
            && e.Locations.Count == 1
            && e.Locations[0].Line == line
            && e.Locations[0].Column == col);
    }

    [Fact]
    public void VariablesRule_DirectivesOnFragmentsMutationsAndUntypedInlineFragments_AreValidated()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType item = builder.Object("Item", t => t.Field("id", ScalarTypes.ID));
        Schema schema = builder
            .Query("Query", q => q
                .Field("a", ScalarTypes.String, arguments: [new ArgumentDefinition("s", ScalarTypes.String)])
                .Field("req", ScalarTypes.String, arguments: [new ArgumentDefinition("id", ScalarTypes.ID.NonNull(), "def")])
                .Field("item", item))
            .Mutation("Mutation", m => m
                .Field("doWork", ScalarTypes.String, arguments: [new ArgumentDefinition("x", ScalarTypes.Int)]))
            .Build();

        // Variables in directives of inline fragment and spread, plus untyped inline fragment { ... { a } }:
        ValidationTestAssertions.AssertValid(new ValidationEngine([new VariablesRule()]).Validate(schema, Parser.Parse("""
            query($f1: Boolean!, $f2: Boolean!) {
              ... on Query @skip(if: $f1) { a }
              ...F @include(if: $f2)
              ... { a }
            }
            fragment F on Query { a }
            """)));

        // Variable in mutation operation:
        ValidationTestAssertions.AssertValid(new ValidationEngine([new VariablesRule()]).Validate(schema, Parser.Parse(
            "mutation($x: Int) { doWork(x: $x) }")));

        // Variable whose named type differs from argument type:
        ValidationTestAssertions.AssertErrors(
            new ValidationEngine([new VariablesRule()]).Validate(schema, Parser.Parse("query($n: Int) { a(s: $n) }")),
            ("Variable '$n' of type 'Int' used in position expecting type 'String'.", 1, 23));

        // Nullable variable in NonNull argument with default is allowed:
        ValidationTestAssertions.AssertValid(new ValidationEngine([new VariablesRule()]).Validate(schema, Parser.Parse(
            "query($id: ID) { req(id: $id) }")));

        // Document with both used and unused fragments:
        ValidationTestAssertions.AssertErrors(
            new ValidationEngine([new VariablesRule()]).Validate(schema, Parser.Parse("""
                { ...Used }
                fragment Used on Query { a }
                fragment Unused on Query { a(s: $missing) }
                """)),
            ("Variable '$missing' is not defined.", 3, 33));
    }

    [Fact]
    public void OverlappingFields_AllShapesCyclesRootFragmentsAndMutations_AreChecked()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType user = builder.Object("User", t => t.Field("name", ScalarTypes.String));
        Schema schema = builder
            .Query("Query", q => q
                .Field("s", ScalarTypes.String)
                .Field("sReq", ScalarTypes.String.NonNull())
                .Field("sList", ScalarTypes.String.ListOf())
                .Field("user", user)
                .Field("a", ScalarTypes.String, arguments: [new ArgumentDefinition("x", ScalarTypes.Int)]))
            .Mutation("Mutation", m => m
                .Field("m", ScalarTypes.String, arguments: [new ArgumentDefinition("x", ScalarTypes.Int)]))
            .Build();

        // List vs non-list, NonNull vs nullable (both orders), scalar vs object:
        Assert.NotEmpty(new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, Parser.Parse("{ f: sList f: s }")));
        Assert.NotEmpty(new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, Parser.Parse("{ f: sReq f: s }")));
        Assert.NotEmpty(new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, Parser.Parse("{ f: s f: sReq }")));
        Assert.NotEmpty(new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, Parser.Parse("{ f: s f: user { name } }")));

        // One field with selection set and same field without selection set (no NRE):
        ValidationTestAssertions.AssertValid(
            new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, Parser.Parse("{ user { name } user }")));

        // Conflict inside unused fragment when rule runs standalone:
        Assert.NotEmpty(new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(
            schema, Parser.Parse("{ s } fragment Unused on Query { x: a(x: 1) x: a(x: 2) }")));

        // Fragment cycle through a field in isolated rule run:
        ValidationTestAssertions.AssertValid(
            new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(
                schema, Parser.Parse("{ ...A } fragment A on Query { user { name } ...A }")));

        // Root fields against fragment fields on Query and Mutation:
        Assert.NotEmpty(new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(
            schema, Parser.Parse("query { a(x: 1) ...Q } fragment Q on Query { a(x: 2) }")));
        Assert.NotEmpty(new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(
            schema, Parser.Parse("mutation { m(x: 1) ...M } fragment M on Mutation { m(x: 2) }")));
    }

    [Theory]
    [InlineData("\U00010000", "U+10000")]
    [InlineData("\U0010FFFF", "U+10FFFF")]
    public void Lexer_SurrogatePairBoundaries_AreHandledInCommentsStringsAndErrors(string pair, string expectedCode)
    {
        // Accepted in string, block string, and comment:
        List<Token> strTokens = new Lexer($"\"{pair}\"").Tokenize();
        Assert.Equal(pair, strTokens[0].Value);

        List<Token> blockTokens = new Lexer($"\"\"\"{pair}\"\"\"").Tokenize();
        Assert.Equal(pair, blockTokens[0].Value);

        List<Token> commentTokens = new Lexer($"# {pair}\na").Tokenize();
        Assert.Equal("a", commentTokens[0].Value);

        // Rejected outside string with exact code point message:
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => new Lexer(pair).Tokenize());
        Assert.Contains($"Unexpected character '{expectedCode}'.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ScalarInt_FloatEqualToIntMinValue_IsAccepted()
    {
        Assert.Equal(int.MinValue, ScalarTypes.Int.ParseValue((float)int.MinValue));
        Assert.Equal(int.MinValue, ScalarTypes.Int.Serialize((float)int.MinValue));
    }

    [Fact]
    public void Parser_StringOnAfterSpread_ThrowsSyntaxException()
    {
        Assert.Throws<GraphQLSyntaxException>(() => Parser.Parse("{ ... \"on\" { a } }"));
    }

    [Fact]
    public async Task GraphQLEngine_CustomValidationEngineAndNullGuards_WorkAsContracted()
    {
        Schema schema = SchemaBuilder.Create().Query("Query", q => q.Field("a", ScalarTypes.String, _ => "ok")).Build();
        GraphQLEngine custom = new(new ValidationEngine([new AlwaysFailRule()]));

        ExecutionResult result = await custom.ExecuteAsync(schema, "{ a }");
        ExecutionTestAssertions.AssertRequestError(result, new ExpectedError("Custom rule failed.", 1, 1));

        await Assert.ThrowsAsync<ArgumentNullException>(() => custom.ExecuteAsync(null!, "{ a }"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => custom.ExecuteAsync(schema, null!));
    }

    [Fact]
    public async Task Mutation_ErrorInNestedField_RecordsExactPathAndLocation()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType item = builder.Object("Item", t => t
            .Field("boom", ScalarTypes.String, _ => throw new InvalidOperationException("NestedMutationBoom")));
        Schema schema = builder
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Mutation("Mutation", m => m.Field("edit", item, _ => new object()))
            .Build();

        ExecutionResult result = await new GraphQLEngine().ExecuteAsync(schema, "mutation { edit { boom } }");
        ExecutionTestAssertions.AssertResult(
            result,
            """{"edit":{"boom":null}}""",
            new ExpectedError("NestedMutationBoom", 1, 19, ["edit", "boom"]));
    }

    [Fact]
    public async Task Cancellation_InsideJsonAndEnumerableListsAndMutationLoop_Propagates()
    {
        using CancellationTokenSource cts1 = new();
        using CancellationTokenSource cts2 = new();
        using CancellationTokenSource cts3 = new();

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("jsonList", ScalarTypes.Int.ListOf(), _ => JsonSerializer.Deserialize<JsonElement>("[1, 2]"))
                .Field("enumList", ScalarTypes.Int.ListOf(), _ => new[] { 1, 2 }))
            .Mutation("Mutation", m => m
                .Field("step1", ScalarTypes.Int, _ => { cts3.Cancel(); return 1; })
                .Field("step2", ScalarTypes.Int, _ => 2))
            .Build();

        // Pre-cancelled before field/list:
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GraphQLEngine().ExecuteAsync(schema, "{ jsonList }", cancellationToken: cts1.Token.CanBeCanceled ? CancelNow(cts1) : default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GraphQLEngine().ExecuteAsync(schema, "{ enumList }", cancellationToken: CancelNow(cts2)));

        // Cancelled during first mutation step before second step:
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GraphQLEngine().ExecuteAsync(schema, "mutation { step1 step2 }", cancellationToken: cts3.Token));
    }

    [Fact]
    public void ExecuteAsync_UnderSingleThreadedSyncContext_DoesNotDeadlockWithAsyncLeaves()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType item = builder.Object("Item", t => t
            .Field("val", ScalarTypes.String.NonNull(), async _ =>
            {
                await Task.Run(() => { }).ConfigureAwait(false);
                return "ok";
            }));
        UnionType u = builder.Union("U", _ => item, item);
        Schema schema = builder
            .Query("Query", q => q
                .Field("obj", item.NonNull(), _ => new object())
                .Field("uni", u, _ => new object())
                .Field("list", item.ListOf(), _ => new[] { new object() })
                .Field("json", ScalarTypes.Int.ListOf(), _ => JsonSerializer.Deserialize<JsonElement>("[1, 2]")))
            .Mutation("Mutation", m => m
                .Field("m", item, _ => new object()))
            .Build();

        SingleThreadSyncContext syncCtx = new();
        GraphQLEngine engine = new();

        syncCtx.RunOnCurrentThread(async () =>
        {
            ExecutionResult qRes = await engine.ExecuteAsync(
                schema,
                "{ obj { val } uni { ... on Item { val } } list { val } json }").ConfigureAwait(false);
            ExecutionTestAssertions.AssertSuccess(
                qRes,
                """{"obj":{"val":"ok"},"uni":{"val":"ok"},"list":[{"val":"ok"}],"json":[1,2]}""");

            ExecutionResult mRes = await engine.ExecuteAsync(schema, "mutation { m { val } }").ConfigureAwait(false);
            ExecutionTestAssertions.AssertSuccess(mRes, """{"m":{"val":"ok"}}""");
        });
    }

    private static CancellationToken CancelNow(CancellationTokenSource cts)
    {
        cts.Cancel();
        return cts.Token;
    }
}
