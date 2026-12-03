using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Validation;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Validation;

public class VariablesAndValuesRulesTests
{
    private static GqlSchema CreateTestSchema()
    {
        SchemaBuilder builder = SchemaBuilder.Create();

        ObjectType user = builder.Object("User", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String.NonNull()));

        builder.Query("Query", q => q
            .Field("user", user,
                arguments: [new ArgumentDefinition("id", ScalarTypes.ID.NonNull())])
            .Field("optUser", user,
                arguments: [new ArgumentDefinition("id", ScalarTypes.ID)])
            .Field("userWithDefault", user,
                arguments: [new ArgumentDefinition("id", ScalarTypes.ID.NonNull(), "default-id")])
            .Field("userWithNullDefault", user,
                arguments: [new ArgumentDefinition("id", ScalarTypes.ID.NonNull(), null)])
            .Field("tags", ScalarTypes.String.ListOf(),
                arguments:
                [
                    new ArgumentDefinition("filter", ScalarTypes.String.ListOf()),
                    new ArgumentDefinition("intList", ScalarTypes.Int.ListOf()),
                    new ArgumentDefinition("requiredItems", ScalarTypes.Int.NonNull().ListOf()),
                    new ArgumentDefinition("nonNullList", ScalarTypes.Int.ListOf().NonNull())
                ])
            .Field("takeInt", ScalarTypes.Int,
                arguments: [new ArgumentDefinition("n", ScalarTypes.Int)]));

        return builder.Build();
    }

    [Fact]
    public void VariablesRule_NullContext_ThrowsArgumentNullException()
    {
        VariablesRule rule = new();
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.Validate(null!)).ParamName);
    }

    [Fact]
    public void VariablesRule_DuplicateAndUnusedAndUndeclaredVariables_ReportsErrors()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query($a: ID!, $a: ID!, $unused: Int) {
              user(id: $a) {
                id
              }
              optUser(id: $missing) {
                id
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new VariablesRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("There can be only one variable named '$a'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$unused' is never used in operation.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$missing' is not defined.", StringComparison.Ordinal));
    }

    [Fact]
    public void VariablesRule_OrphanFragmentWithUndeclaredVariableInDirectiveAndArg_ReportsErrors()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query {
              takeInt(n: 1)
            }
            fragment Orphan on Query @dir(arg: $orphanDirVar) {
              takeInt(n: $orphanArgVar)
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new VariablesRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Variable '$orphanDirVar' is not defined.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$orphanArgVar' is not defined.", StringComparison.Ordinal));
    }

    [Fact]
    public void VariablesRule_VariablesInsideListsObjectsDirectivesInlineAndNamedFragments_AreTracked()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query($inOpDir: Boolean = true, $item: Int, $inObj: Int, $inInline: ID!, $inFrag: ID!, $flag: Boolean!)
            @opDir(if: $inOpDir) {
              ... on Query {
                a: user(id: $inInline) { id }
                ...FragFields
              }
              tags(intList: [$item], requiredItems: [$item])
              takeInt(n: { k: $inObj })
            }
            fragment FragFields on Query {
              b: user(id: $inFrag) @skip(if: $flag) { id }
              ...FragFields
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new VariablesRule()]).Validate(schema, doc);

        Assert.DoesNotContain(errors, e => e.Message.Contains("never used", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$item' of type 'Int' used in position expecting type 'Int!'.", StringComparison.Ordinal));
    }

    [Fact]
    public void VariablesRule_VariableDirective_IsWalkedWithoutReportingUnusedErrorForUsedVariable()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query($usedVar: Int @varDir(flag: true)) {
              takeInt(n: $usedVar)
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new VariablesRule()]).Validate(schema, doc);

        Assert.Empty(errors);
    }

    [Fact]
    public void VariablesRule_TypeCompatibilityAndDefaultAllowanceMatrix_ValidatesSpecRules()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query(
              $idWithDef: ID = "1",
              $idWithNullDef: ID = null,
              $optId: ID,
              $reqId: ID!,
              $nonNullIntList: [Int!]!,
              $nullableIntList: [Int],
              $singleInt: Int
            ) {
              a: user(id: $idWithDef) { id }
              b: user(id: $idWithNullDef) { id }
              c: userWithDefault(id: $optId) { id }
              d: userWithNullDefault(id: $optId) { id }
              e: optUser(id: $reqId) { id }
              f: tags(intList: $nonNullIntList, requiredItems: $nonNullIntList, nonNullList: $nonNullIntList)
              g: tags(requiredItems: $nullableIntList, nonNullList: $nullableIntList)
              h: tags(filter: $singleInt)
              i: takeInt(n: $nullableIntList)
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new VariablesRule()]).Validate(schema, doc);

        // Allowed: $idWithDef -> ID!, $optId -> ID! = "default-id", $reqId -> ID, $nonNullIntList -> [Int!] and [Int]!
        Assert.DoesNotContain(errors, e => e.Message.Contains("$idWithDef", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Message.Contains("$reqId", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.Message.Contains("$nonNullIntList", StringComparison.Ordinal));

        // Rejected:
        Assert.Contains(errors, e => e.Message.Contains("Variable '$idWithNullDef' of type 'ID' used in position expecting type 'ID!'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$optId' of type 'ID' used in position expecting type 'ID!'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$nullableIntList' of type '[Int]' used in position expecting type '[Int!]'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$nullableIntList' of type '[Int]' used in position expecting type '[Int]!'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$nullableIntList' of type '[Int]' used in position expecting type 'Int'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Variable '$singleInt' of type 'Int' used in position expecting type '[String]'.", StringComparison.Ordinal));
    }

    [Fact]
    public void VariablesRule_DepthLimitCutoff_StopsWithoutOverflow()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query($v: Int) {
              tags(filter: [[$v]])
              user(id: "1") {
                ... on User {
                  id
                }
              }
            }
            """);

        ValidationContext context = new(schema, doc, maxDepth: 1);
        new VariablesRule().Validate(context);

        Assert.Contains(context.Errors, e => e.Message.Contains("Variable '$v' is never used", StringComparison.Ordinal));
    }

    [Fact]
    public void ValuesOfCorrectTypeRule_NullArguments_ThrowArgumentNullException()
    {
        GqlSchema schema = CreateTestSchema();
        ValidationContext context = new(schema, Parser.Parse("{ takeInt(n: 1) }"));
        ValuesOfCorrectTypeRule rule = new();
        VariableDefinitionNode varDef = new() { Name = "x", Type = new NamedTypeNode { Name = "Int" } };
        FieldNode field = new() { Name = "takeInt" };
        DirectiveNode directive = new() { Name = "skip" };

        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.Validate(null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterVariableDefinition(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterVariableDefinition(varDef, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterField(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterField(field, null!)).ParamName);
        Assert.Equal("node", Assert.Throws<ArgumentNullException>(() => rule.EnterDirective(null!, context)).ParamName);
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.EnterDirective(directive, null!)).ParamName);
    }

    [Fact]
    public void ValuesOfCorrectTypeRule_VariableDefaultsAndArguments_ValidateLiteralsListsObjectsAndNulls()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query(
              $okInt: Int = 5,
              $okNull: Int = null,
              $okSingleList: [Int] = 7,
              $badNonNull: Int! = null,
              $badListItem: [Int!] = [1, null],
              $badScalarList: Int = [1, 2],
              $badScalarObj: Int = { a: 1, a: 2 },
              $badLiteral: Int = "ten",
              $flag: Boolean! = true
            ) {
              a: takeInt(n: $okInt)
              b: takeInt(n: 42, n: "ignored-dup", unknownArg: "ignored")
              c: takeInt(n: "bad-arg-str")
              d: takeInt(n: 99999999999999)
              e: takeInt(n: null)
              f: user(id: null) { id }
              g: tags(filter: "single-ok", requiredItems: [1, 2])
              h: takeInt(n: 1) @skip(if: $flag) @include(if: null) @custom(if: "ignored")
              i: takeInt(n: 1) @skip(if: "not-bool")
              j: unknownField(x: 1)
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new ValuesOfCorrectTypeRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Expected value of type 'Int!', found null.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Expected value of type 'Int', found a list value.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("There can be only one input field named 'a'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Expected value of type 'Int', found an object value.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Expected value of type 'ID!', found null.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Expected value of type 'Boolean!', found null.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Int cannot represent", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Boolean cannot represent", StringComparison.Ordinal));
    }

    [Fact]
    public void ValuesOfCorrectTypeRule_ExceedingMaxDepthInNestedList_StopsSafely()
    {
        GqlSchema schema = CreateTestSchema();
        DocumentNode doc = Parser.Parse("""
            query($x: [[[Int]]] = [[[1]]]) {
              takeInt(n: 1)
            }
            """);

        ValidationContext context = new(schema, doc, maxDepth: 1);
        new ValuesOfCorrectTypeRule().Validate(context);

        Assert.Contains(context.Errors, e => e.Message.Contains("Query exceeds maximum validation nesting depth of 1.", StringComparison.Ordinal));
    }
}
