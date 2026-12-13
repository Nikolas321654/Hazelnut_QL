using HazelnutQL.Core.Execution;
using HazelnutQL.Core.TypeSystem;

namespace HazelnutQL.Core.Tests.Execution;

public class EndToEndTests
{
    private sealed record UserModel(string Id, string? Name, int Age);
    private sealed record ArticleModel(string Id, string Title);

    [Fact]
    public async Task BasicQueries_ScalarsNestedObjectsListsAliasesAndArguments_Work()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType userType = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), ctx => ((UserModel)ctx.Source!).Id)
            .Field("name", ScalarTypes.String.NonNull(), ctx => ((UserModel)ctx.Source!).Name)
            .Field("age", ScalarTypes.Int, ctx => ((UserModel)ctx.Source!).Age));

        UserModel[] users =
        [
            new UserModel("1", "Alice", 30),
            new UserModel("2", "Bob", 25)
        ];

        Schema schema = builder.Query("Query", q => q
            .Field("user", userType,
                ctx => users.FirstOrDefault(u => u.Id == (string)ctx.Arguments["id"]!),
                new ArgumentDefinition("id", ScalarTypes.ID.NonNull()))
            .Field("users", userType.ListOf(), _ => users))
            .Build();

        GraphQLEngine engine = new();
        ExecutionResult result = await engine.ExecuteAsync(schema, """
            {
              firstUser: user(id: "1") {
                id
                displayName: name
                age
              }
              users {
                id
                name
              }
            }
            """);

        Assert.False(result.HasErrors);
        Assert.NotNull(result.Data);

        IReadOnlyDictionary<string, object?> firstUser = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data["firstUser"]);
        Assert.Equal("1", firstUser["id"]);
        Assert.Equal("Alice", firstUser["displayName"]);
        Assert.Equal(30, firstUser["age"]);

        IReadOnlyList<object?> userList = Assert.IsAssignableFrom<IReadOnlyList<object?>>(result.Data["users"]);
        Assert.Equal(2, userList.Count);
    }

    [Fact]
    public async Task ParallelQueriesVsSequentialMutations_RespectConcurrencySemantics()
    {
        TaskCompletionSource aStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource bStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task allStarted = Task.WhenAll(aStarted.Task, bStarted.Task, cStarted.Task);

        List<string> mutationLog = [];
        Lock logLock = new();
        int counter = 0;

        async ValueTask<object?> Mutate(string name)
        {
            lock (logLock)
            {
                mutationLog.Add($"enter:{name}");
            }

            await Task.Yield();
            int value = Interlocked.Increment(ref counter);

            lock (logLock)
            {
                mutationLog.Add($"leave:{name}");
            }

            return value;
        }

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("a", ScalarTypes.Int, async _ => { aStarted.SetResult(); await allStarted; return 1; })
                .Field("b", ScalarTypes.Int, async _ => { bStarted.SetResult(); await allStarted; return 2; })
                .Field("c", ScalarTypes.Int, async _ => { cStarted.SetResult(); await allStarted; return 3; }))
            .Mutation("Mutation", m => m
                .Field("first", ScalarTypes.Int, _ => Mutate("first"))
                .Field("second", ScalarTypes.Int, _ => Mutate("second"))
                .Field("third", ScalarTypes.Int, _ => Mutate("third")))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult queryResult = await engine.ExecuteAsync(schema, "{ a b c }").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(queryResult.HasErrors);
        Assert.Equal(1, queryResult.Data!["a"]);
        Assert.Equal(2, queryResult.Data!["b"]);
        Assert.Equal(3, queryResult.Data!["c"]);

        ExecutionResult mutationResult = await engine.ExecuteAsync(schema, "mutation { first second third }");
        Assert.False(mutationResult.HasErrors);
        Assert.Equal(
            ["enter:first", "leave:first", "enter:second", "leave:second", "enter:third", "leave:third"],
            mutationLog);
        Assert.Equal(1, mutationResult.Data!["first"]);
        Assert.Equal(2, mutationResult.Data!["second"]);
        Assert.Equal(3, mutationResult.Data!["third"]);
    }

    [Fact]
    public async Task VariablesAndCoercion_AppliesDefaultsAndRejectsMissingRequired()
    {
        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("search", ScalarTypes.String,
                    ctx => $"{ctx.Arguments["filter"]}:{ctx.Arguments["limit"]}",
                    new ArgumentDefinition("filter", ScalarTypes.String.NonNull()),
                    new ArgumentDefinition("limit", ScalarTypes.Int, 5)))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult ok = await engine.ExecuteAsync(
            schema,
            "query($filter: String!, $limit: Int = 20) { search(filter: $filter, limit: $limit) }",
            new Dictionary<string, object?> { ["filter"] = "books" });
        ExecutionTestAssertions.AssertSuccess(ok, """{"search":"books:20"}""");

        ExecutionResult coercedInt = await engine.ExecuteAsync(
            schema,
            "query($filter: String!, $limit: Int = 20) { search(filter: $filter, limit: $limit) }",
            new Dictionary<string, object?>
            {
                ["filter"] = "books",
                ["limit"] = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>("7")
            });
        ExecutionTestAssertions.AssertSuccess(coercedInt, """{"search":"books:7"}""");

        ExecutionResult missing = await engine.ExecuteAsync(
            schema,
            "query($filter: String!) { search(filter: $filter) }",
            new Dictionary<string, object?>());
        ExecutionTestAssertions.AssertRequestError(
            missing,
            new ExpectedError("Variable '$filter' of required type 'String!' was not provided.", 1, 7));
    }

    [Fact]
    public async Task FragmentsAndSelectionMerging_ExpandWithoutDuplication()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType userType = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), ctx => ((UserModel)ctx.Source!).Id)
            .Field("name", ScalarTypes.String.NonNull(), ctx => ((UserModel)ctx.Source!).Name)
            .Field("age", ScalarTypes.Int, ctx => ((UserModel)ctx.Source!).Age));

        Schema schema = builder.Query("Query", q => q
            .Field("user", userType, _ => new UserModel("1", "Alice", 30)))
            .Build();

        GraphQLEngine engine = new();
        ExecutionResult result = await engine.ExecuteAsync(schema, """
            {
              user {
                id
                ...UserFields
                ... on User {
                  name
                  age
                }
              }
            }
            fragment UserFields on User {
              id
              name
            }
            """);

        Assert.False(result.HasErrors);
        IReadOnlyDictionary<string, object?> user = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data!["user"]);
        Assert.Equal(3, user.Count);
        Assert.Equal("1", user["id"]);
        Assert.Equal("Alice", user["name"]);
        Assert.Equal(30, user["age"]);
    }

    [Fact]
    public async Task UnionPolymorphism_ResolvesConcreteTypesAndFiltersInlineFragments()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType userType = builder.Object("User", u => u
            .Field("name", ScalarTypes.String.NonNull(), ctx => ((UserModel)ctx.Source!).Name));
        ObjectType articleType = builder.Object("Article", a => a
            .Field("title", ScalarTypes.String.NonNull(), ctx => ((ArticleModel)ctx.Source!).Title));

        UnionType searchUnion = builder.Union(
            "SearchResult",
            obj => obj switch
            {
                UserModel => userType,
                ArticleModel => articleType,
                _ => null
            },
            userType,
            articleType);

        Schema schema = builder.Query("Query", q => q
            .Field("search", searchUnion.ListOf(), _ => new object[]
            {
                new UserModel("1", "Alice", 30),
                new ArticleModel("10", "GraphQL Core")
            }))
            .Build();

        GraphQLEngine engine = new();
        ExecutionResult result = await engine.ExecuteAsync(schema, """
            {
              search {
                ... on User {
                  name
                }
                ... on Article {
                  title
                }
              }
            }
            """);

        Assert.False(result.HasErrors);
        IReadOnlyList<object?> items = Assert.IsAssignableFrom<IReadOnlyList<object?>>(result.Data!["search"]);
        Assert.Equal(2, items.Count);

        IReadOnlyDictionary<string, object?> item0 = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(items[0]);
        Assert.Equal("Alice", item0["name"]);
        Assert.False(item0.ContainsKey("title"));

        IReadOnlyDictionary<string, object?> item1 = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(items[1]);
        Assert.Equal("GraphQL Core", item1["title"]);
        Assert.False(item1.ContainsKey("name"));
    }

    [Fact]
    public async Task Directives_SkipAndInclude_OmitNodesWithoutCallingResolvers()
    {
        bool secretResolverCalled = false;
        bool skippedResolverCalled = false;
        bool bothResolverCalled = false;

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("public", ScalarTypes.String, _ => "ok")
                .Field("secret", ScalarTypes.String, _ => { secretResolverCalled = true; return "hidden"; })
                .Field("skipped", ScalarTypes.String, _ => { skippedResolverCalled = true; return "nope"; })
                .Field("both", ScalarTypes.String, _ => { bothResolverCalled = true; return "both"; }))
            .Build();

        GraphQLEngine engine = new();
        ExecutionResult result = await engine.ExecuteAsync(
            schema,
            "query($inc: Boolean!, $skp: Boolean!) { public secret @include(if: $inc) skipped @skip(if: $skp) both @skip(if: $skp) @include(if: true) }",
            new Dictionary<string, object?> { ["inc"] = false, ["skp"] = true });

        ExecutionTestAssertions.AssertSuccess(result, """{"public":"ok"}""");
        Assert.False(secretResolverCalled);
        Assert.False(skippedResolverCalled);
        Assert.False(bothResolverCalled);
    }

    [Fact]
    public async Task NullBubbling_NonNullFieldReturningNullOrThrowing_BubblesToNearestNullableParent()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType profileType = builder.Object("Profile", p => p
            .Field("bio", ScalarTypes.String.NonNull(), _ => null)
            .Field("throws", ScalarTypes.String.NonNull(), _ => throw new InvalidOperationException("Boom")));

        ObjectType userType = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), _ => "1")
            .Field("nullableProfile", profileType, _ => new object())
            .Field("requiredProfile", profileType.NonNull(), _ => new object()));

        Schema schema = builder.Query("Query", q => q
            .Field("nullableUser", userType, _ => new object())
            .Field("requiredUser", userType.NonNull(), _ => new object()))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult res1 = await engine.ExecuteAsync(schema, "{ nullableUser { id nullableProfile { bio } } }");
        ExecutionTestAssertions.AssertResult(
            res1,
            """{"nullableUser":{"id":"1","nullableProfile":null}}""",
            new ExpectedError("Cannot return null for non-nullable field 'bio'.", 1, 39, ["nullableUser", "nullableProfile", "bio"]));

        ExecutionResult res2 = await engine.ExecuteAsync(schema, "{ requiredUser { requiredProfile { throws } } }");
        ExecutionTestAssertions.AssertResult(
            res2,
            null,
            new ExpectedError("Boom", 1, 36, ["requiredUser", "requiredProfile", "throws"]));
    }

    [Fact]
    public async Task NegativeValidation_HaltsBeforeCallingResolvers()
    {
        bool resolverCalled = false;
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType userType = builder.Object("User", u => u
            .Field("name", ScalarTypes.String, _ => { resolverCalled = true; return "Alice"; }));

        Schema schema = builder.Query("Query", q => q
            .Field("user", userType, _ => { resolverCalled = true; return new object(); }))
            .Build();

        GraphQLEngine engine = new();

        ExecutionResult res = await engine.ExecuteAsync(schema, """
            {
              user {
                ...A
                nonExistent
              }
            }
            fragment A on User { ...B }
            fragment B on User { ...A }
            """);

        ExecutionTestAssertions.AssertRequestError(
            res,
            new ExpectedError("Cannot spread fragment 'A' within itself (fragment cycle detected).", 8, 22),
            new ExpectedError("Cannot query field 'nonExistent' on type 'User'.", 4, 5));
        Assert.False(resolverCalled);
    }
}
