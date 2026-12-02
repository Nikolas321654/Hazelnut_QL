using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Validation;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Validation;

public class ValidationTests
{
    private static GqlSchema CreateTestSchema()
    {
        var builder = SchemaBuilder.Create();

        var user = builder.Object("User", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String.NonNull())
            .Field("age", ScalarTypes.Int));

        var article = builder.Object("Article", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("title", ScalarTypes.String.NonNull()));

        var searchResult = builder.Union("SearchResult", _ => null, user, article);

        builder.Query("Query", q => q
            .Field("user", user, arguments: new ArgumentDefinition("id", ScalarTypes.ID.NonNull()))
            .Field("users", user.ListOf(), arguments: new ArgumentDefinition("limit", ScalarTypes.Int, 10))
            .Field("search", searchResult.ListOf(), arguments: new ArgumentDefinition("term", ScalarTypes.String.NonNull())));

        return builder.Build();
    }

    [Fact]
    public void ValidQuery_ProducesNoErrors()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("""
            query GetUser($id: ID!, $showAge: Boolean = true) {
              user(id: $id) {
                id
                ...UserName
                age @include(if: $showAge)
              }
            }
            fragment UserName on User {
              name
            }
            """);

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Empty(errors);
    }

    [Fact]
    public void NonExistentField_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("{ user(id: \"1\") { id unknownField } }");

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("unknownField", StringComparison.Ordinal));
    }

    [Fact]
    public void ScalarWithSelectionSet_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("{ user(id: \"1\") { name { sub } } }");

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("must not have a selection", StringComparison.Ordinal));
    }

    [Fact]
    public void ObjectWithoutSelectionSet_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("{ user(id: \"1\") }");

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("must have a selection", StringComparison.Ordinal));
    }

    [Fact]
    public void FragmentOnScalar_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("""
            {
              user(id: "1") {
                name {
                  ... on String {
                    x
                  }
                }
              }
            }
            """);

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("scalar type", StringComparison.Ordinal));
    }

    [Fact]
    public void IncompatibleFragmentTypeCondition_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("""
            {
              user(id: "1") {
                ... on Article {
                  title
                }
              }
            }
            """);

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("can never be of type 'Article'", StringComparison.Ordinal));
    }

    [Fact]
    public void CyclicFragments_AreDetectedByThreeColorDfs()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("""
            {
              user(id: "1") {
                ...FragA
              }
            }
            fragment FragA on User {
              id
              ...FragB
            }
            fragment FragB on User {
              name
              ...FragA
            }
            """);

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("cycle", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UnusedAndUndeclaredVariables_ReportErrors()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("""
            query($unused: Int) {
              user(id: $missing) {
                id
              }
            }
            """);

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("unused", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("missing", StringComparison.Ordinal));
    }

    [Fact]
    public void IncompatibleVariableType_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("""
            query($id: Int!) {
              user(id: $id) {
                id
              }
            }
            """);

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("expecting type 'ID!'", StringComparison.Ordinal));
    }

    [Fact]
    public void NullableVariablePassedToNonNullArgWithoutDefault_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("""
            query($id: ID) {
              user(id: $id) {
                id
              }
            }
            """);

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("expecting type 'ID!'", StringComparison.Ordinal));
    }

    [Fact]
    public void MutationWithoutSchemaMutationType_ReportsError()
    {
        var schema = CreateTestSchema();
        var doc = Parser.Parse("mutation { anything }");

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("not configured for mutations", StringComparison.Ordinal));
    }
}
