using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Execution;

public class VariableCoercerTests
{
    private static GqlSchema CreateSchema() =>
        SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Build();

    [Fact]
    public void Coerce_AppliesDefaultValueWhenOptionalVariableMissing()
    {
        var doc = Parser.Parse("query($limit: Int = 10, $filter: String!) { ping }");
        var op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        var result = VariableCoercer.Coerce(
            CreateSchema(),
            op,
            new Dictionary<string, object?> { ["filter"] = "active" });

        Assert.False(result.HasErrors);
        Assert.Equal(10, result.Values["limit"]);
        Assert.Equal("active", result.Values["filter"]);
    }

    [Fact]
    public void Coerce_MissingRequiredNonNullVariable_ReturnsError()
    {
        var doc = Parser.Parse("query($filter: String!) { ping }");
        var op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        var result = VariableCoercer.Coerce(CreateSchema(), op, null);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Errors, e => e.Message.Contains("filter", StringComparison.Ordinal));
    }

    [Fact]
    public void Coerce_InvalidScalarValue_ReturnsError()
    {
        var doc = Parser.Parse("query($limit: Int!) { ping }");
        var op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        var result = VariableCoercer.Coerce(
            CreateSchema(),
            op,
            new Dictionary<string, object?> { ["limit"] = "not-an-int" });

        Assert.True(result.HasErrors);
    }

    [Fact]
    public void Coerce_ListVariable_CoercesElements()
    {
        var doc = Parser.Parse("query($ids: [ID!]!) { ping }");
        var op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);

        var result = VariableCoercer.Coerce(
            CreateSchema(),
            op,
            new Dictionary<string, object?> { ["ids"] = new object[] { 1, "two" } });

        Assert.False(result.HasErrors);
        var list = Assert.IsType<List<object?>>(result.Values["ids"]);
        Assert.Equal(["1", "two"], list);
    }
}
