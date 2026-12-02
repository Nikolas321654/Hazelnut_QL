using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Execution.Interfaces;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Schema;

public class SchemaAndBuilderTests
{
    private sealed class CustomInputOnlyType(string name) : IInputType
    {
        public string Name { get; } = name;
    }

    private sealed class CustomBareGraphQLType(string name) : IGraphQLType
    {
        public string Name { get; } = name;
    }

    private sealed class CustomTypeNode : TypeNode;

    [Fact]
    public async Task SchemaBuilder_FluentConfiguration_BuildsSchemaWithSyncAndAsyncResolvers()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType user = builder.Object("User", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String.NonNull(), ctx => (string?)ctx.Source)
            .Field("asyncTag", ScalarTypes.String, async ctx =>
            {
                await Task.CompletedTask;
                return $"tag:{ctx.Arguments["prefix"]}";
            }, new ArgumentDefinition("prefix", ScalarTypes.String, "def")));
        ObjectType article = builder.Object("Article", t => t.Field("title", ScalarTypes.String));
        UnionType search = builder.Union("SearchResult", _ => user, user, article);

        GqlSchema schema = builder
            .Query("Query", t => t
                .Field("search", search.ListOf(), _ => new object[] { "x" },
                    new ArgumentDefinition("term", ScalarTypes.String.NonNull()))
                .Field("nullableSync", ScalarTypes.String, _ => null))
            .Mutation("Mutation", t => t.Field("noop", ScalarTypes.Boolean, _ => true))
            .Build();

        Assert.Equal("Query", schema.Query.Name);
        Assert.NotNull(schema.Mutation);
        Assert.Equal("Mutation", schema.Mutation.Name);
        Assert.Same(user, schema.GetType("User"));
        Assert.Same(article, schema.GetType("Article"));
        Assert.Same(search, schema.GetType("SearchResult"));
        Assert.Same(ScalarTypes.Int, schema.GetType("Int"));

        Assert.Null(user.Fields["id"].Resolver);
        Assert.Equal("Ann", await user.Fields["name"].Resolver!(new ResolveFieldContext { Source = "Ann" }));
        Assert.Null(await schema.Query.Fields["nullableSync"].Resolver!(new ResolveFieldContext()));
        Assert.Equal("tag:v1", await user.Fields["asyncTag"].Resolver!(
            new ResolveFieldContext { Arguments = new Dictionary<string, object?> { ["prefix"] = "v1" } }));
        Assert.Equal(true, await schema.Mutation.Fields["noop"].Resolver!(new ResolveFieldContext()));
    }

    [Fact]
    public void SchemaBuilder_QueryAndMutationWithPrebuiltObjectTypes_SetsRootTypes()
    {
        ObjectType query = new ObjectType("RootQuery").AddField(new FieldDefinition("ping", ScalarTypes.String));
        ObjectType mutation = new ObjectType("RootMutation").AddField(new FieldDefinition("pong", ScalarTypes.Boolean));

        GqlSchema schema = SchemaBuilder.Create()
            .Query(query)
            .Mutation(mutation)
            .Build();

        Assert.Same(query, schema.Query);
        Assert.Same(mutation, schema.Mutation);
    }

    [Fact]
    public void SchemaBuilder_WithoutQuery_ThrowsInvalidOperationException()
    {
        SchemaBuilder builder = SchemaBuilder.Create()
            .Mutation("Mutation", t => t.Field("noop", ScalarTypes.Boolean));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("Schema requires a Query root type.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SchemaBuilder_NullArguments_ThrowArgumentNullExceptionWithParamName()
    {
        SchemaBuilder builder = SchemaBuilder.Create();

        Assert.Equal("configure", Assert.Throws<ArgumentNullException>(() => builder.Object("User", null!)).ParamName);
        Assert.Equal("members", Assert.Throws<ArgumentNullException>(() => builder.Union("U", _ => null, null!)).ParamName);
        Assert.Equal("query", Assert.Throws<ArgumentNullException>(() => builder.Query((ObjectType)null!)).ParamName);
        Assert.Equal("mutation", Assert.Throws<ArgumentNullException>(() => builder.Mutation((ObjectType)null!)).ParamName);
        Assert.Equal("resolver", Assert.Throws<ArgumentNullException>(() =>
            builder.Object("User", t => t.Field("bad", ScalarTypes.String, (Func<IResolveFieldContext, object?>)null!))).ParamName);
    }

    [Fact]
    public void Schema_Constructor_NullQuery_ThrowsArgumentNullException()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => new GqlSchema(null!));
        Assert.Equal("query", ex.ParamName);
    }

    [Fact]
    public void Schema_TypesAndGetType_ExposeBuiltInsCustomScalarsAndOrdinalLookup()
    {
        ScalarType dateScalar = new("Date", v => v, v => v);
        ScalarType argOnlyScalar = new("Cursor", v => v, v => v);
        ObjectType query = new ObjectType("Query")
            .AddField(new FieldDefinition("today", dateScalar, null,
                [new ArgumentDefinition("after", argOnlyScalar.NonNull())]));

        GqlSchema schema = new(query);

        Assert.Null(schema.Mutation);
        Assert.Same(dateScalar, schema.Types["Date"]);
        Assert.Same(argOnlyScalar, schema.Types["Cursor"]);
        Assert.Same(query, schema.Types["Query"]);
        Assert.Same(ScalarTypes.Int, schema.Types["Int"]);
        Assert.Same(ScalarTypes.Float, schema.Types["Float"]);
        Assert.Same(ScalarTypes.String, schema.Types["String"]);
        Assert.Same(ScalarTypes.Boolean, schema.Types["Boolean"]);
        Assert.Same(ScalarTypes.ID, schema.Types["ID"]);

        Assert.Null(schema.GetType("int"));
        Assert.False(schema.Types.ContainsKey("int"));
        Assert.Null(schema.GetType("Missing"));

        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => schema.GetType(null!));
        Assert.Equal("name", ex.ParamName);
    }

    [Fact]
    public void Schema_CyclicAndSharedTypeGraphs_RegisterIdempotently()
    {
        ObjectType node = new("Node");
        node.AddField(new FieldDefinition("id", ScalarTypes.ID));
        node.AddField(new FieldDefinition("next", node));

        ObjectType author = new("Author");
        ObjectType book = new("Book");
        author.AddField(new FieldDefinition("books", book.ListOf()));
        book.AddField(new FieldDefinition("author", author));

        ObjectType query = new ObjectType("Query")
            .AddField(new FieldDefinition("node", node))
            .AddField(new FieldDefinition("author", author));
        ObjectType mutation = new ObjectType("Mutation")
            .AddField(new FieldDefinition("updateNode", node));

        GqlSchema schema = new(query, mutation);

        Assert.Same(node, schema.GetType("Node"));
        Assert.Same(author, schema.GetType("Author"));
        Assert.Same(book, schema.GetType("Book"));
    }

    [Fact]
    public void Schema_DuplicateObjectTypeNames_ThrowsInvalidOperationException()
    {
        ObjectType first = new ObjectType("Dup").AddField(new FieldDefinition("a", ScalarTypes.Int));
        ObjectType second = new ObjectType("Dup").AddField(new FieldDefinition("b", ScalarTypes.Int));
        ObjectType query = new ObjectType("Query")
            .AddField(new FieldDefinition("first", first))
            .AddField(new FieldDefinition("second", second));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => new GqlSchema(query));
        Assert.Contains("Schema contains two different types named 'Dup'.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Schema_DuplicateQueryAndMutationName_ThrowsInvalidOperationException()
    {
        ObjectType query = new ObjectType("Root").AddField(new FieldDefinition("a", ScalarTypes.Int));
        ObjectType mutation = new ObjectType("Root").AddField(new FieldDefinition("b", ScalarTypes.Int));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => new GqlSchema(query, mutation));
        Assert.Contains("Schema contains two different types named 'Root'.", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Int")]
    [InlineData("Float")]
    [InlineData("String")]
    [InlineData("Boolean")]
    [InlineData("ID")]
    public void Schema_CustomObjectOrScalarCollidingWithBuiltInScalar_ThrowsInvalidOperationException(string builtInName)
    {
        ObjectType collidingObject = new ObjectType(builtInName).AddField(new FieldDefinition("x", ScalarTypes.Int));
        ObjectType queryWithObj = new ObjectType("Query").AddField(new FieldDefinition("bad", collidingObject));

        InvalidOperationException objEx = Assert.Throws<InvalidOperationException>(() => new GqlSchema(queryWithObj));
        Assert.Contains($"Schema contains two different types named '{builtInName}'.", objEx.Message, StringComparison.Ordinal);

        ScalarType collidingScalar = new(builtInName, v => v, v => v);
        ObjectType queryWithScalar = new ObjectType("Query").AddField(new FieldDefinition("bad", collidingScalar));

        InvalidOperationException scalarEx = Assert.Throws<InvalidOperationException>(() => new GqlSchema(queryWithScalar));
        Assert.Contains($"Schema contains two different types named '{builtInName}'.", scalarEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Schema_EmptyUnion_ThrowsInvalidOperationException()
    {
        UnionType emptyUnion = new("SearchResult", _ => null);
        ObjectType query = new ObjectType("Query").AddField(new FieldDefinition("search", emptyUnion.ListOf()));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => new GqlSchema(query));
        Assert.Contains("Union 'SearchResult' must have at least one member type.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Schema_NonOutputFieldType_ThrowsInvalidOperationExceptionWithFieldAndTypeNames()
    {
        CustomInputOnlyType inputOnly = new("FilterInput");
        CustomBareGraphQLType bare = new("Opaque");

        foreach (IGraphQLType invalidFieldType in new IGraphQLType[]
        {
            inputOnly,
            inputOnly.ListOf(),
            inputOnly.NonNull(),
            bare,
            bare.ListOf().NonNull()
        })
        {
            ObjectType query = new ObjectType("Query").AddField(new FieldDefinition("bad", invalidFieldType));

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => new GqlSchema(query));
            Assert.Contains($"Field 'Query.bad' must have an output type, got '{invalidFieldType.Name}'.", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Schema_NonInputArgumentType_ThrowsInvalidOperationExceptionWithArgumentAndFieldNames()
    {
        ObjectType user = new ObjectType("User").AddField(new FieldDefinition("id", ScalarTypes.ID));
        UnionType union = new UnionType("SearchResult", _ => user).AddPossibleType(user);
        CustomBareGraphQLType bare = new("Opaque");

        foreach (IGraphQLType invalidArgType in new IGraphQLType[]
        {
            user,
            user.ListOf(),
            user.NonNull(),
            user.NonNull().ListOf().NonNull(),
            union,
            union.ListOf(),
            bare
        })
        {
            ObjectType query = new ObjectType("Query")
                .AddField(new FieldDefinition("find", ScalarTypes.String, null,
                    [new ArgumentDefinition("filter", invalidArgType)]));

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => new GqlSchema(query));
            Assert.Contains($"Argument 'filter' on field 'Query.find' must have an input type, got '{invalidArgType.Name}'.", ex.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Schema_FreezesAllReachableObjectsAndUnions_WhileLeavingUnreachableTypesMutable()
    {
        ObjectType member = new ObjectType("Member").AddField(new FieldDefinition("id", ScalarTypes.ID));
        ObjectType mutationObj = new ObjectType("MutationPayload").AddField(new FieldDefinition("ok", ScalarTypes.Boolean));
        ObjectType unreachableObj = new("Unreachable");
        UnionType union = new UnionType("Result", _ => member).AddPossibleType(member);
        UnionType unreachableUnion = new UnionType("UnusedUnion", _ => unreachableObj).AddPossibleType(unreachableObj);

        ObjectType query = new ObjectType("Query").AddField(new FieldDefinition("result", union));
        ObjectType mutation = new ObjectType("Mutation").AddField(new FieldDefinition("run", mutationObj));
        _ = new GqlSchema(query, mutation);

        Assert.Throws<InvalidOperationException>(() => query.AddField(new FieldDefinition("x", ScalarTypes.Int)));
        Assert.Throws<InvalidOperationException>(() => mutation.AddField(new FieldDefinition("x", ScalarTypes.Int)));
        Assert.Throws<InvalidOperationException>(() => member.AddField(new FieldDefinition("x", ScalarTypes.Int)));
        Assert.Throws<InvalidOperationException>(() => mutationObj.AddField(new FieldDefinition("x", ScalarTypes.Int)));
        Assert.Throws<InvalidOperationException>(() => union.AddPossibleType(unreachableObj));

        unreachableObj.AddField(new FieldDefinition("added", ScalarTypes.String));
        unreachableUnion.AddPossibleType(member);
        Assert.True(unreachableObj.Fields.ContainsKey("added"));
        Assert.Equal(2, unreachableUnion.PossibleTypes.Count);
    }

    [Fact]
    public void Schema_ResolveType_ResolvesNamedListAndNonNullTypes()
    {
        ObjectType user = new ObjectType("User").AddField(new FieldDefinition("id", ScalarTypes.ID));
        GqlSchema schema = new(new ObjectType("Query").AddField(new FieldDefinition("user", user)));

        IGraphQLType? resolvedUser = schema.ResolveType(new NamedTypeNode { Name = "User" });
        IGraphQLType? resolvedList = schema.ResolveType(new ListTypeNode { ElementType = new NamedTypeNode { Name = "Int" } });
        IGraphQLType? resolvedNonNullList = schema.ResolveType(new NonNullTypeNode
        {
            InnerType = new ListTypeNode
            {
                ElementType = new NonNullTypeNode
                {
                    InnerType = new NamedTypeNode { Name = "String" }
                }
            }
        });

        Assert.Same(user, resolvedUser);
        Assert.Equal("[Int]", resolvedList?.Name);
        Assert.Equal("[String!]!", resolvedNonNullList?.Name);
    }

    [Fact]
    public void Schema_ResolveType_ReturnsNullForUnknownOrInvalidWrappers()
    {
        GqlSchema schema = new(new ObjectType("Query").AddField(new FieldDefinition("ok", ScalarTypes.Boolean)));

        Assert.Null(schema.ResolveType(new NamedTypeNode { Name = "Unknown" }));
        Assert.Null(schema.ResolveType(new ListTypeNode { ElementType = new NamedTypeNode { Name = "Unknown" } }));
        Assert.Null(schema.ResolveType(new NonNullTypeNode { InnerType = new NamedTypeNode { Name = "Unknown" } }));
        Assert.Null(schema.ResolveType(new NonNullTypeNode
        {
            InnerType = new NonNullTypeNode
            {
                InnerType = new NamedTypeNode { Name = "Int" }
            }
        }));
        Assert.Null(schema.ResolveType(new CustomTypeNode()));
    }

    [Fact]
    public void Schema_ResolveType_EnforcesExactMaxDepthBoundary()
    {
        GqlSchema schema = new(new ObjectType("Query").AddField(new FieldDefinition("ok", ScalarTypes.Boolean)));
        ListTypeNode depthThree = new()
        {
            ElementType = new ListTypeNode
            {
                ElementType = new NamedTypeNode { Name = "Int" }
            }
        };

        IGraphQLType? atLimit = schema.ResolveType(depthThree, maxDepth: 3);
        IGraphQLType? belowLimit = schema.ResolveType(depthThree, maxDepth: 2);

        Assert.NotNull(atLimit);
        Assert.Equal("[[Int]]", atLimit.Name);
        Assert.Null(belowLimit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Schema_ResolveType_NonPositiveMaxDepth_ThrowsArgumentOutOfRangeException(int maxDepth)
    {
        GqlSchema schema = new(new ObjectType("Query").AddField(new FieldDefinition("ok", ScalarTypes.Boolean)));

        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            schema.ResolveType(new NamedTypeNode { Name = "Int" }, maxDepth));
        Assert.Equal("maxDepth", ex.ParamName);
    }

    [Fact]
    public void Schema_ResolveType_NullTypeNode_ThrowsArgumentNullException()
    {
        GqlSchema schema = new(new ObjectType("Query").AddField(new FieldDefinition("ok", ScalarTypes.Boolean)));

        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => schema.ResolveType(null!));
        Assert.Equal("typeNode", ex.ParamName);
    }

    [Fact]
    public void Schema_IsInputTypeIsOutputTypeAndUnwrap_FollowTypeContracts()
    {
        ObjectType obj = new("User");
        UnionType union = new("Search", _ => obj);
        CustomInputOnlyType inputOnly = new("Filter");
        CustomBareGraphQLType bare = new("Opaque");

        Assert.True(GqlSchema.IsInputType(ScalarTypes.String));
        Assert.True(GqlSchema.IsInputType(ScalarTypes.String.ListOf().NonNull()));
        Assert.True(GqlSchema.IsInputType(inputOnly.NonNull().ListOf()));
        Assert.False(GqlSchema.IsInputType(obj));
        Assert.False(GqlSchema.IsInputType(obj.ListOf().NonNull()));
        Assert.False(GqlSchema.IsInputType(union));
        Assert.False(GqlSchema.IsInputType(bare));

        Assert.True(GqlSchema.IsOutputType(ScalarTypes.Int));
        Assert.True(GqlSchema.IsOutputType(obj.NonNull().ListOf()));
        Assert.True(GqlSchema.IsOutputType(union.ListOf()));
        Assert.False(GqlSchema.IsOutputType(inputOnly));
        Assert.False(GqlSchema.IsOutputType(inputOnly.ListOf()));
        Assert.False(GqlSchema.IsOutputType(bare));

        IGraphQLType deeplyWrapped = obj.NonNull().ListOf().NonNull().ListOf();
        Assert.Same(obj, GqlSchema.Unwrap(deeplyWrapped));
        Assert.Same(ScalarTypes.ID, GqlSchema.Unwrap(ScalarTypes.ID));
    }

    [Fact]
    public void Schema_StaticTypeHelpers_NullType_ThrowArgumentNullException()
    {
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => GqlSchema.IsInputType(null!)).ParamName);
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => GqlSchema.IsOutputType(null!)).ParamName);
        Assert.Equal("type", Assert.Throws<ArgumentNullException>(() => GqlSchema.Unwrap(null!)).ParamName);
    }
}
