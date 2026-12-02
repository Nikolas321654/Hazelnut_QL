using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Execution.Interfaces;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Schema;

public class TypeSystemTests
{
    [Fact]
    public void ListType_ValidElementType_ComposesNameAndToString()
    {
        ListType listType = new(ScalarTypes.String);

        Assert.Same(ScalarTypes.String, listType.ElementType);
        Assert.Equal("[String]", listType.Name);
        Assert.Equal("[String]", listType.ToString());
    }

    [Fact]
    public void ListType_NestedViaExtension_ComposesBracketedName()
    {
        ListType matrix = ScalarTypes.Int.NonNull().ListOf().NonNull().ListOf();

        Assert.Equal("[[Int!]!]", matrix.Name);
        Assert.Equal("[[Int!]!]", matrix.ToString());
    }

    [Fact]
    public void ListType_NullElementType_ThrowsArgumentNullException()
    {
        ArgumentNullException directEx = Assert.Throws<ArgumentNullException>(() => new ListType(null!));
        Assert.Equal("elementType", directEx.ParamName);

        ArgumentNullException extEx = Assert.Throws<ArgumentNullException>(() => ((IGraphQLType)null!).ListOf());
        Assert.Equal("elementType", extEx.ParamName);
    }

    [Fact]
    public void NonNullType_ValidInnerType_ComposesNameAndToString()
    {
        NonNullType nonNull = ScalarTypes.String.NonNull();

        Assert.Same(ScalarTypes.String, nonNull.InnerType);
        Assert.Equal("String!", nonNull.Name);
        Assert.Equal("String!", nonNull.ToString());
    }

    [Fact]
    public void NonNullType_NullInnerType_ThrowsArgumentNullException()
    {
        ArgumentNullException directEx = Assert.Throws<ArgumentNullException>(() => new NonNullType(null!));
        Assert.Equal("innerType", directEx.ParamName);

        ArgumentNullException extEx = Assert.Throws<ArgumentNullException>(() => ((IGraphQLType)null!).NonNull());
        Assert.Equal("innerType", extEx.ParamName);
    }

    [Fact]
    public void NonNullType_DoubleWrapping_ThrowsArgumentException()
    {
        NonNullType inner = ScalarTypes.Int.NonNull();

        ArgumentException ex = Assert.Throws<ArgumentException>(() => inner.NonNull());

        Assert.Equal("innerType", ex.ParamName);
        Assert.Contains("NonNullType cannot wrap another NonNullType.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ArgumentDefinition_WithoutDefault_SetsHasDefaultValueFalse()
    {
        ArgumentDefinition arg = new("id", ScalarTypes.ID.NonNull());

        Assert.Equal("id", arg.Name);
        Assert.Equal("ID!", arg.Type.Name);
        Assert.False(arg.HasDefaultValue);
        Assert.Null(arg.DefaultValue);
    }

    [Fact]
    public void ArgumentDefinition_WithNonNullDefault_SetsHasDefaultValueTrue()
    {
        ArgumentDefinition arg = new("limit", ScalarTypes.Int, 10);

        Assert.Equal("limit", arg.Name);
        Assert.Same(ScalarTypes.Int, arg.Type);
        Assert.True(arg.HasDefaultValue);
        Assert.Equal(10, arg.DefaultValue);
    }

    [Fact]
    public void ArgumentDefinition_WithExplicitNullDefault_SetsHasDefaultValueTrueAndNullValue()
    {
        ArgumentDefinition arg = new("filter", ScalarTypes.String, null);

        Assert.Equal("filter", arg.Name);
        Assert.Same(ScalarTypes.String, arg.Type);
        Assert.True(arg.HasDefaultValue);
        Assert.Null(arg.DefaultValue);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ArgumentDefinition_InvalidName_ThrowsArgumentExceptionOnBothConstructors(string? invalidName)
    {
        ArgumentException twoArgEx = Assert.ThrowsAny<ArgumentException>(() => new ArgumentDefinition(invalidName!, ScalarTypes.Int));
        Assert.Equal("name", twoArgEx.ParamName);

        ArgumentException threeArgEx = Assert.ThrowsAny<ArgumentException>(() => new ArgumentDefinition(invalidName!, ScalarTypes.Int, 1));
        Assert.Equal("name", threeArgEx.ParamName);
    }

    [Fact]
    public void ArgumentDefinition_NullType_ThrowsArgumentNullExceptionOnBothConstructors()
    {
        ArgumentNullException twoArgEx = Assert.Throws<ArgumentNullException>(() => new ArgumentDefinition("a", null!));
        Assert.Equal("type", twoArgEx.ParamName);

        ArgumentNullException threeArgEx = Assert.Throws<ArgumentNullException>(() => new ArgumentDefinition("a", null!, 1));
        Assert.Equal("type", threeArgEx.ParamName);
    }

    [Fact]
    public void FieldDefinition_MinimalConstructor_HasNullResolverAndEmptyArguments()
    {
        FieldDefinition field = new("title", ScalarTypes.String);

        Assert.Equal("title", field.Name);
        Assert.Same(ScalarTypes.String, field.Type);
        Assert.Null(field.Resolver);
        Assert.Empty(field.Arguments);
    }

    [Fact]
    public async Task FieldDefinition_WithResolverAndCaseDistinctArguments_PreservesAll()
    {
        Func<IResolveFieldContext, ValueTask<object?>> resolver = ctx => ValueTask.FromResult<object?>(ctx.Arguments["id"]);
        ArgumentDefinition lower = new("id", ScalarTypes.ID);
        ArgumentDefinition upper = new("ID", ScalarTypes.Int);

        FieldDefinition field = new("user", ScalarTypes.String, resolver, [lower, upper]);

        Assert.Same(resolver, field.Resolver);
        Assert.Equal(2, field.Arguments.Count);
        Assert.Same(lower, field.Arguments["id"]);
        Assert.Same(upper, field.Arguments["ID"]);

        ResolveFieldContext context = new()
        {
            Arguments = new Dictionary<string, object?> { ["id"] = "u-1" }
        };
        Assert.Equal("u-1", await field.Resolver!(context));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FieldDefinition_InvalidName_ThrowsArgumentException(string? invalidName)
    {
        ArgumentException ex = Assert.ThrowsAny<ArgumentException>(() => new FieldDefinition(invalidName!, ScalarTypes.String));
        Assert.Equal("name", ex.ParamName);
    }

    [Fact]
    public void FieldDefinition_NullType_ThrowsArgumentNullException()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => new FieldDefinition("f", null!));
        Assert.Equal("type", ex.ParamName);
    }

    [Fact]
    public void FieldDefinition_NullElementInArguments_ThrowsArgumentNullException()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() =>
            new FieldDefinition("f", ScalarTypes.Int, null, [null!]));
        Assert.Equal("argument", ex.ParamName);
    }

    [Fact]
    public void FieldDefinition_DuplicateArgumentName_ThrowsArgumentExceptionWithDetails()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => new FieldDefinition(
            "users",
            ScalarTypes.Int,
            null,
            [new ArgumentDefinition("limit", ScalarTypes.Int), new ArgumentDefinition("limit", ScalarTypes.Int)]));

        Assert.Equal("arguments", ex.ParamName);
        Assert.Contains("Duplicate argument 'limit' on field 'users'.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectType_ValidNameAndFields_AddsOrdinalFieldsAndReturnsSelf()
    {
        ObjectType user = new("User");
        FieldDefinition lower = new("id", ScalarTypes.ID);
        FieldDefinition upper = new("ID", ScalarTypes.Int);

        Assert.Equal("User", user.Name);
        Assert.Equal("User", user.ToString());
        Assert.Empty(user.Fields);

        ObjectType returned = user.AddField(lower).AddField(upper);

        Assert.Same(user, returned);
        Assert.Equal(2, user.Fields.Count);
        Assert.Same(lower, user.Fields["id"]);
        Assert.Same(upper, user.Fields["ID"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ObjectType_InvalidName_ThrowsArgumentException(string? invalidName)
    {
        ArgumentException ex = Assert.ThrowsAny<ArgumentException>(() => new ObjectType(invalidName!));
        Assert.Equal("name", ex.ParamName);
    }

    [Fact]
    public void ObjectType_AddNullField_ThrowsArgumentNullException()
    {
        ObjectType obj = new("User");

        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => obj.AddField(null!));
        Assert.Equal("field", ex.ParamName);
    }

    [Fact]
    public void ObjectType_DuplicateField_ThrowsInvalidOperationExceptionWithNames()
    {
        ObjectType obj = new ObjectType("User").AddField(new FieldDefinition("id", ScalarTypes.ID));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            obj.AddField(new FieldDefinition("id", ScalarTypes.ID)));

        Assert.Contains("Type 'User' already defines field 'id'.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectType_AddFieldAfterSchemaFreeze_ThrowsInvalidOperationException()
    {
        ObjectType query = new ObjectType("Query").AddField(new FieldDefinition("ok", ScalarTypes.Boolean));
        _ = new GqlSchema(query);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            query.AddField(new FieldDefinition("late", ScalarTypes.String)));

        Assert.Contains("Cannot add field 'late' to type 'Query' after it has been registered in a Schema.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnionType_MembersAndResolveType_PreserveOrderAndReferenceMembership()
    {
        ObjectType user = new ObjectType("User").AddField(new FieldDefinition("id", ScalarTypes.ID));
        ObjectType article = new ObjectType("Article").AddField(new FieldDefinition("title", ScalarTypes.String));
        ObjectType sameNameDifferentInstance = new("User");

        UnionType union = new("SearchResult", src => src switch
        {
            string => user,
            int => article,
            _ => null
        });

        Assert.Equal("SearchResult", union.Name);
        Assert.Equal("SearchResult", union.ToString());
        Assert.Empty(union.PossibleTypes);

        UnionType returned = union.AddPossibleType(user).AddPossibleType(article);

        Assert.Same(union, returned);
        Assert.Equal(2, union.PossibleTypes.Count);
        Assert.Same(user, union.PossibleTypes[0]);
        Assert.Same(article, union.PossibleTypes[1]);
        Assert.True(union.Contains(user));
        Assert.True(union.Contains(article));
        Assert.False(union.Contains(sameNameDifferentInstance));
        Assert.Same(user, union.ResolveType("x"));
        Assert.Same(article, union.ResolveType(1));
        Assert.Null(union.ResolveType(true));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void UnionType_InvalidName_ThrowsArgumentException(string? invalidName)
    {
        ArgumentException ex = Assert.ThrowsAny<ArgumentException>(() => new UnionType(invalidName!, _ => null));
        Assert.Equal("name", ex.ParamName);
    }

    [Fact]
    public void UnionType_NullResolveType_ThrowsArgumentNullException()
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => new UnionType("U", null!));
        Assert.Equal("resolveType", ex.ParamName);
    }

    [Fact]
    public void UnionType_NullArgumentsToMethods_ThrowArgumentNullException()
    {
        UnionType union = new("U", _ => null);

        ArgumentNullException addEx = Assert.Throws<ArgumentNullException>(() => union.AddPossibleType(null!));
        Assert.Equal("type", addEx.ParamName);

        ArgumentNullException containsEx = Assert.Throws<ArgumentNullException>(() => union.Contains(null!));
        Assert.Equal("type", containsEx.ParamName);
    }

    [Fact]
    public void UnionType_DuplicatePossibleType_ThrowsInvalidOperationExceptionWithNames()
    {
        ObjectType user = new("User");
        UnionType union = new UnionType("SearchResult", _ => user).AddPossibleType(user);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => union.AddPossibleType(user));

        Assert.Contains("Union 'SearchResult' already contains type 'User'.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnionType_AddPossibleTypeAfterSchemaFreeze_ThrowsInvalidOperationException()
    {
        ObjectType user = new ObjectType("User").AddField(new FieldDefinition("id", ScalarTypes.ID));
        ObjectType extra = new ObjectType("Extra").AddField(new FieldDefinition("id", ScalarTypes.ID));
        UnionType union = new UnionType("SearchResult", _ => user).AddPossibleType(user);
        ObjectType query = new ObjectType("Query").AddField(new FieldDefinition("search", union));
        _ = new GqlSchema(query);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => union.AddPossibleType(extra));

        Assert.Contains("Cannot add member 'Extra' to union 'SearchResult' after it has been registered in a Schema.", ex.Message, StringComparison.Ordinal);
    }
}
