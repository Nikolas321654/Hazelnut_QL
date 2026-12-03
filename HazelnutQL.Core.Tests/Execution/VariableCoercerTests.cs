using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Schema;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Execution;

public class VariableCoercerTests
{
    private static GqlSchema CreateSchema()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType user = builder.Object("User", u => u.Field("id", ScalarTypes.ID));
        return builder.Query("Query", q => q
            .Field("ping", ScalarTypes.String)
            .Field("user", user))
            .Build();
    }

    [Fact]
    public void Coerce_NullSchemaOrOperation_ThrowsArgumentNullException()
    {
        GqlSchema schema = CreateSchema();
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(Parser.Parse("{ ping }").Definitions[0]);

        Assert.Equal("schema", Assert.Throws<ArgumentNullException>(() => VariableCoercer.Coerce(null!, op, null)).ParamName);
        Assert.Equal("operation", Assert.Throws<ArgumentNullException>(() => VariableCoercer.Coerce(schema, null!, null)).ParamName);
    }

    [Fact]
    public void Coerce_AppliesDefaultValueWhenOptionalVariableMissing_AndOmitsWithoutDefault()
    {
        DocumentNode doc = Parser.Parse("query($limit: Int = 10, $opt: String, $filter: String!) { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        VariableCoercionResult result = VariableCoercer.Coerce(
            CreateSchema(),
            op,
            new Dictionary<string, object?> { ["filter"] = "active" });

        Assert.False(result.HasErrors);
        Assert.Equal(10, result.Values["limit"]);
        Assert.Equal("active", result.Values["filter"]);
        Assert.False(result.Values.ContainsKey("opt"));
    }

    [Fact]
    public void Coerce_UnknownOrNonInputVariableType_ReturnsError()
    {
        DocumentNode doc = Parser.Parse("query($u1: Unknown, $u2: User) { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        VariableCoercionResult result = VariableCoercer.Coerce(CreateSchema(), op, null);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Errors, e => e.Message.Contains("Variable '$u1' has unknown or non-input type.", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Message.Contains("Variable '$u2' has unknown or non-input type.", StringComparison.Ordinal));
    }

    [Fact]
    public void Coerce_InvalidDefaultValue_RecordsErrorAtDefaultValueLocation()
    {
        DocumentNode doc = Parser.Parse("query($limit: Int = \"bad\", $req: Int! = null) { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        VariableCoercionResult result = VariableCoercer.Coerce(CreateSchema(), op, null);

        Assert.True(result.HasErrors);
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(op.VariableDefinitions[0].DefaultValue!.Location, result.Errors[0].Locations[0]);
        Assert.Equal(op.VariableDefinitions[1].DefaultValue!.Location, result.Errors[1].Locations[0]);
    }

    [Fact]
    public void Coerce_ExplicitNullForNonNullWithDefault_RejectsNullInsteadOfUsingDefault()
    {
        DocumentNode doc = Parser.Parse("query($limit: Int! = 10) { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        VariableCoercionResult result = VariableCoercer.Coerce(
            CreateSchema(),
            op,
            new Dictionary<string, object?> { ["limit"] = null });

        Assert.True(result.HasErrors);
        Assert.Contains(result.Errors, e => e.Message.Contains("Expected non-null value for '$limit' of type 'Int!'.", StringComparison.Ordinal));
    }

    [Fact]
    public void Coerce_MissingRequiredNonNullVariable_ReturnsError()
    {
        DocumentNode doc = Parser.Parse("query($filter: String!) { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        VariableCoercionResult result = VariableCoercer.Coerce(CreateSchema(), op, null);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Errors, e => e.Message.Contains("Variable '$filter' of required type 'String!' was not provided.", StringComparison.Ordinal));
    }

    [Fact]
    public void Coerce_InvalidScalarValue_ReturnsError()
    {
        DocumentNode doc = Parser.Parse("query($limit: Int!) { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        VariableCoercionResult result = VariableCoercer.Coerce(
            CreateSchema(),
            op,
            new Dictionary<string, object?> { ["limit"] = "not-an-int" });

        Assert.True(result.HasErrors);
    }

    [Fact]
    public void Coerce_ListVariable_CoercesElements()
    {
        DocumentNode doc = Parser.Parse("query($ids: [ID!]!) { ping }");
        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        VariableCoercionResult result = VariableCoercer.Coerce(
            CreateSchema(),
            op,
            new Dictionary<string, object?> { ["ids"] = new object[] { 1, "two" } });

        Assert.False(result.HasErrors);
        List<object?> list = Assert.IsType<List<object?>>(result.Values["ids"]);
        Assert.Equal(["1", "two"], list);
    }
}
