using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Schema;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Execution;

public class EndToEndTests
{
    private sealed record UserModel(string Id, string? Name, int Age);
    private sealed record ArticleModel(string Id, string Title);

    [Fact]
    public async Task BasicQueries_ScalarsNestedObjectsListsAliasesAndArguments_Work()
    {
        var builder = SchemaBuilder.Create();
        var userType = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), ctx => ((UserModel)ctx.Source!).Id)
            .Field("name", ScalarTypes.String.NonNull(), ctx => ((UserModel)ctx.Source!).Name)
            .Field("age", ScalarTypes.Int, ctx => ((UserModel)ctx.Source!).Age));

        var users = new[]
        {
            new UserModel("1", "Alice", 30),
            new UserModel("2", "Bob", 25)
        };

        var schema = builder.Query("Query", q => q
            .Field("user", userType,
                ctx => users.FirstOrDefault(u => u.Id == (string)ctx.Arguments["id"]!),
                new ArgumentDefinition("id", ScalarTypes.ID.NonNull()))
            .Field("users", userType.ListOf(), _ => users))
            .Build();

        var engine = new GraphQLEngine();
        var result = await engine.ExecuteAsync(schema, """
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

        var firstUser = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data["firstUser"]);
        Assert.Equal("1", firstUser["id"]);
        Assert.Equal("Alice", firstUser["displayName"]);
        Assert.Equal(30, firstUser["age"]);

        var userList = Assert.IsAssignableFrom<IReadOnlyList<object?>>(result.Data["users"]);
        Assert.Equal(2, userList.Count);
    }

    [Fact]
    public async Task ParallelQueriesVsSequentialMutations_RespectConcurrencySemantics()
    {
        // Query: each root resolver signals that it has started and then waits for all three
        // to have started. The query can only complete if the resolvers truly overlap.
        var aStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allStarted = Task.WhenAll(aStarted.Task, bStarted.Task, cStarted.Task);

        // Mutation: every resolver logs entry and exit; strictly serial execution means the log
        // never shows a resolver entering while another one is still inside.
        var mutationLog = new List<string>();
        var logLock = new Lock();
        var counter = 0;

        async ValueTask<object?> Mutate(string name)
        {
            lock (logLock)
            {
                mutationLog.Add($"enter:{name}");
            }

            await Task.Yield();
            var value = Interlocked.Increment(ref counter);

            lock (logLock)
            {
                mutationLog.Add($"leave:{name}");
            }

            return value;
        }

        var schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("a", ScalarTypes.Int, async _ => { aStarted.SetResult(); await allStarted; return 1; })
                .Field("b", ScalarTypes.Int, async _ => { bStarted.SetResult(); await allStarted; return 2; })
                .Field("c", ScalarTypes.Int, async _ => { cStarted.SetResult(); await allStarted; return 3; }))
            .Mutation("Mutation", m => m
                .Field("first", ScalarTypes.Int, _ => Mutate("first"))
                .Field("second", ScalarTypes.Int, _ => Mutate("second"))
                .Field("third", ScalarTypes.Int, _ => Mutate("third")))
            .Build();

        var engine = new GraphQLEngine();

        var queryResult = await engine.ExecuteAsync(schema, "{ a b c }").WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(queryResult.HasErrors);
        Assert.Equal(1, queryResult.Data!["a"]);
        Assert.Equal(2, queryResult.Data!["b"]);
        Assert.Equal(3, queryResult.Data!["c"]);

        var mutationResult = await engine.ExecuteAsync(schema, "mutation { first second third }");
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
        var schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("search", ScalarTypes.String,
                    ctx => $"{ctx.Arguments["filter"]}:{ctx.Arguments["limit"]}",
                    new ArgumentDefinition("filter", ScalarTypes.String.NonNull()),
                    new ArgumentDefinition("limit", ScalarTypes.Int, 10)))
            .Build();

        var engine = new GraphQLEngine();

        var ok = await engine.ExecuteAsync(
            schema,
            "query($filter: String!, $limit: Int = 10) { search(filter: $filter, limit: $limit) }",
            new Dictionary<string, object?> { ["filter"] = "books" });

        Assert.False(ok.HasErrors);
        Assert.Equal("books:10", ok.Data!["search"]);

        var missing = await engine.ExecuteAsync(
            schema,
            "query($filter: String!) { search(filter: $filter) }",
            new Dictionary<string, object?>());

        Assert.True(missing.HasErrors);
        Assert.Null(missing.Data);
    }

    [Fact]
    public async Task FragmentsAndSelectionMerging_ExpandWithoutDuplication()
    {
        var builder = SchemaBuilder.Create();
        var userType = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), ctx => ((UserModel)ctx.Source!).Id)
            .Field("name", ScalarTypes.String.NonNull(), ctx => ((UserModel)ctx.Source!).Name)
            .Field("age", ScalarTypes.Int, ctx => ((UserModel)ctx.Source!).Age));

        var schema = builder.Query("Query", q => q
            .Field("user", userType, _ => new UserModel("1", "Alice", 30)))
            .Build();

        var engine = new GraphQLEngine();
        var result = await engine.ExecuteAsync(schema, """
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
        var user = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(result.Data!["user"]);
        Assert.Equal(3, user.Count);
        Assert.Equal("1", user["id"]);
        Assert.Equal("Alice", user["name"]);
        Assert.Equal(30, user["age"]);
    }

    [Fact]
    public async Task UnionPolymorphism_ResolvesConcreteTypesAndFiltersInlineFragments()
    {
        var builder = SchemaBuilder.Create();
        var userType = builder.Object("User", u => u
            .Field("name", ScalarTypes.String.NonNull(), ctx => ((UserModel)ctx.Source!).Name));
        var articleType = builder.Object("Article", a => a
            .Field("title", ScalarTypes.String.NonNull(), ctx => ((ArticleModel)ctx.Source!).Title));

        var searchUnion = builder.Union(
            "SearchResult",
            obj => obj switch
            {
                UserModel => userType,
                ArticleModel => articleType,
                _ => null
            },
            userType,
            articleType);

        var schema = builder.Query("Query", q => q
            .Field("search", searchUnion.ListOf(), _ => new object[]
            {
                new UserModel("1", "Alice", 30),
                new ArticleModel("10", "GraphQL Core")
            }))
            .Build();

        var engine = new GraphQLEngine();
        var result = await engine.ExecuteAsync(schema, """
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
        var items = Assert.IsAssignableFrom<IReadOnlyList<object?>>(result.Data!["search"]);
        Assert.Equal(2, items.Count);

        var item0 = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(items[0]);
        Assert.Equal("Alice", item0["name"]);
        Assert.False(item0.ContainsKey("title"));

        var item1 = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(items[1]);
        Assert.Equal("GraphQL Core", item1["title"]);
        Assert.False(item1.ContainsKey("name"));
    }

    [Fact]
    public async Task Directives_SkipAndInclude_OmitNodesWithoutCallingResolvers()
    {
        var secretResolverCalled = false;
        var skippedResolverCalled = false;

        var schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("public", ScalarTypes.String, _ => "ok")
                .Field("secret", ScalarTypes.String, _ => { secretResolverCalled = true; return "hidden"; })
                .Field("skipped", ScalarTypes.String, _ => { skippedResolverCalled = true; return "nope"; }))
            .Build();

        var engine = new GraphQLEngine();
        var result = await engine.ExecuteAsync(
            schema,
            "query($inc: Boolean!, $skp: Boolean!) { public secret @include(if: $inc) skipped @skip(if: $skp) }",
            new Dictionary<string, object?> { ["inc"] = false, ["skp"] = true });

        Assert.False(result.HasErrors);
        Assert.Single(result.Data!);
        Assert.Equal("ok", result.Data!["public"]);
        Assert.False(secretResolverCalled);
        Assert.False(skippedResolverCalled);
    }

    [Fact]
    public async Task NullBubbling_NonNullFieldReturningNullOrThrowing_BubblesToNearestNullableParent()
    {
        var builder = SchemaBuilder.Create();
        var profileType = builder.Object("Profile", p => p
            .Field("bio", ScalarTypes.String.NonNull(), _ => null)
            .Field("throws", ScalarTypes.String.NonNull(), _ => throw new InvalidOperationException("Boom")));

        var userType = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), _ => "1")
            .Field("nullableProfile", profileType, _ => new object())
            .Field("requiredProfile", profileType.NonNull(), _ => new object()));

        var schema = builder.Query("Query", q => q
            .Field("nullableUser", userType, _ => new object())
            .Field("requiredUser", userType.NonNull(), _ => new object()))
            .Build();

        var engine = new GraphQLEngine();

        // Bubbles from bio (NonNull) -> nullableProfile (nullable), so nullableUser remains intact.
        var res1 = await engine.ExecuteAsync(schema, "{ nullableUser { id nullableProfile { bio } } }");
        Assert.True(res1.HasErrors);
        Assert.NotNull(res1.Data);
        var userObj = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(res1.Data["nullableUser"]);
        Assert.Equal("1", userObj["id"]);
        Assert.Null(userObj["nullableProfile"]);

        // Bubbles from throws (NonNull) -> requiredProfile (NonNull) -> requiredUser (NonNull) -> entire Data becomes null.
        var res2 = await engine.ExecuteAsync(schema, "{ requiredUser { requiredProfile { throws } } }");
        Assert.True(res2.HasErrors);
        Assert.Contains(res2.Errors, e => e.Message.Contains("Boom", StringComparison.Ordinal));
        Assert.Null(res2.Data);
    }

    [Fact]
    public async Task NegativeValidation_HaltsBeforeCallingResolvers()
    {
        var resolverCalled = false;
        var builder = SchemaBuilder.Create();
        var userType = builder.Object("User", u => u
            .Field("name", ScalarTypes.String, _ => { resolverCalled = true; return "Alice"; }));

        var schema = builder.Query("Query", q => q
            .Field("user", userType, _ => { resolverCalled = true; return new object(); }))
            .Build();

        var engine = new GraphQLEngine();

        var res = await engine.ExecuteAsync(schema, """
            {
              user {
                ...A
                nonExistent
              }
            }
            fragment A on User { ...B }
            fragment B on User { ...A }
            """);

        Assert.True(res.HasErrors);
        Assert.Null(res.Data);
        Assert.False(resolverCalled);
    }
}
