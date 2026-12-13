using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Validation;

public class OverlappingFieldsCanBeMergedTests
{
    private sealed class CustomValueNode : ValueNode;

    private static Schema CreateMergeSchema()
    {
        SchemaBuilder builder = SchemaBuilder.Create();

        ObjectType profile = builder.Object("Profile", t => t
            .Field("bio", ScalarTypes.String)
            .Field("score", ScalarTypes.Int));

        ObjectType comment = builder.Object("Comment", t => t
            .Field("bio", ScalarTypes.String)
            .Field("likes", ScalarTypes.Int));

        ObjectType user = builder.Object("User", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("name", ScalarTypes.String.NonNull())
            .Field("title", ScalarTypes.String.NonNull())
            .Field("nickname", ScalarTypes.String)
            .Field("aliasName", ScalarTypes.String)
            .Field("tags", ScalarTypes.String.ListOf())
            .Field("reqTags", ScalarTypes.String.NonNull().ListOf())
            .Field("profile", profile));

        ObjectType article = builder.Object("Article", t => t
            .Field("id", ScalarTypes.ID.NonNull())
            .Field("title", ScalarTypes.String.NonNull())
            .Field("summary", ScalarTypes.String)
            .Field("score", ScalarTypes.Int)
            .Field("tags", ScalarTypes.String.ListOf())
            .Field("profile", comment));

        UnionType searchResult = builder.Union("SearchResult", _ => null, user, article);
        UnionType userOrProfile = builder.Union("UserOrProfile", _ => null, user, profile);

        builder.Query("Query", q => q
            .Field("user", user,
                arguments:
                [
                    new ArgumentDefinition("id", ScalarTypes.ID),
                    new ArgumentDefinition("flag", ScalarTypes.Boolean),
                    new ArgumentDefinition("limit", ScalarTypes.Int),
                    new ArgumentDefinition("ratio", ScalarTypes.Float),
                    new ArgumentDefinition("tags", ScalarTypes.String.ListOf()),
                    new ArgumentDefinition("filter", ScalarTypes.String)
                ])
            .Field("search", searchResult.ListOf())
            .Field("userOrProfile", userOrProfile));

        return builder.Build();
    }

    [Fact]
    public void Validate_NullContext_ThrowsArgumentNullException()
    {
        OverlappingFieldsCanBeMergedRule rule = new();
        Assert.Equal("context", Assert.Throws<ArgumentNullException>(() => rule.Validate(null!)).ParamName);
    }

    [Fact]
    public void Validate_CompatibleMergesWithReorderedArgumentsAndDisjointUnionShapes_ProducesNoErrors()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            query($a: Int) {
              user(id: "1", flag: true, limit: $a, ratio: 1.5, tags: ["x", "y"], filter: { k: null, mode: ASC }) {
                id
                profile { bio }
              }
              user(filter: { mode: ASC, k: null }, tags: ["x", "y"], ratio: 1.5, limit: $a, flag: true, id: "1") {
                id
                profile { score }
              }
              search {
                ... on User {
                  label: name
                  extra: profile { bio }
                }
                ... on Article {
                  label: title
                  extra: profile { likes }
                }
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_DifferentFieldNamesOnOverlappingParents_ReportsConflicts()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            {
              user(id: "1") {
                x: name
                ... on User {
                  x: title
                }
              }
              search {
                ... on SearchResult {
                  ... on User {
                    y: nickname
                  }
                }
                ... on User {
                  y: aliasName
                }
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Fields 'x' conflict because 'name' and 'title' are different fields.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fields 'y' conflict because 'aliasName' and 'nickname' are different fields.", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_OverlappingUnionsAndUnionObjectPair_ChecksParentOverlap()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            {
              search {
                ... on User {
                  ... on UserOrProfile {
                    ... on User {
                      z: name
                    }
                  }
                }
                ... on SearchResult {
                  ... on User {
                    z: nickname
                  }
                }
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Fields 'z' conflict because", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_IncompatibleResponseShapesAcrossDisjointTypes_ReportsTypeConflicts()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            {
              search {
                ... on User {
                  nonNullVsNull: name
                  nullVsNonNull: nickname
                  listVsScalar: tags
                  scalarVsList: nickname
                  elemNonNullVsNull: reqTags
                  diffScalars: id
                }
                ... on Article {
                  nonNullVsNull: summary
                  nullVsNonNull: title
                  listVsScalar: summary
                  scalarVsList: tags
                  elemNonNullVsNull: tags
                  diffScalars: score
                }
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Fields 'nonNullVsNull' conflict because they return conflicting types 'String' and 'String!'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fields 'nullVsNonNull' conflict because they return conflicting types 'String!' and 'String'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fields 'listVsScalar' conflict because they return conflicting types 'String' and '[String]'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fields 'scalarVsList' conflict because they return conflicting types '[String]' and 'String'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fields 'elemNonNullVsNull' conflict because they return conflicting types '[String]' and '[String!]'.", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fields 'diffScalars' conflict because they return conflicting types 'Int' and 'ID!'.", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_DifferingArgumentsAcrossAllValueNodeKinds_ReportsArgumentConflicts()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            query($v1: Int, $v2: Int) {
              diffCount1: user(id: "1") { id }
              diffCount1: user { id }

              diffName: user(id: "1") { id }
              diffName: user(filter: "1") { id }

              diffKind: user(id: 1) { id }
              diffKind: user(id: "1") { id }

              diffVar: user(limit: $v1) { id }
              diffVar: user(limit: $v2) { id }

              diffInt: user(limit: 1) { id }
              diffInt: user(limit: 2) { id }

              diffFloat: user(ratio: 1.5) { id }
              diffFloat: user(ratio: 2.5) { id }

              diffBool: user(flag: true) { id }
              diffBool: user(flag: false) { id }

              diffEnum: user(filter: ASC) { id }
              diffEnum: user(filter: DESC) { id }

              diffListLen: user(tags: ["a"]) { id }
              diffListLen: user(tags: ["a", "b"]) { id }

              diffListElem: user(tags: ["a", "b"]) { id }
              diffListElem: user(tags: ["a", "c"]) { id }

              diffObjCount: user(filter: { a: 1 }) { id }
              diffObjCount: user(filter: { a: 1, b: 2 }) { id }

              diffObjKey: user(filter: { a: 1 }) { id }
              diffObjKey: user(filter: { b: 1 }) { id }

              diffObjVal: user(filter: { a: 1 }) { id }
              diffObjVal: user(filter: { a: 2 }) { id }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        Assert.Equal(13, errors.Count);
        Assert.All(errors, e => Assert.Contains("differing arguments", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_CustomValueNodeAndMaxDepthInAreValuesEqual_HandlesEdgeCases()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode customDoc = new()
        {
            Definitions =
            [
                new OperationDefinitionNode
                {
                    Operation = OperationType.Query,
                    SelectionSet = new SelectionSetNode
                    {
                        Selections =
                        [
                            new FieldNode
                            {
                                Name = "user",
                                Arguments = [new ArgumentNode { Name = "id", Value = new CustomValueNode() }],
                                SelectionSet = new SelectionSetNode { Selections = [new FieldNode { Name = "id" }] }
                            },
                            new FieldNode
                            {
                                Name = "user",
                                Arguments = [new ArgumentNode { Name = "id", Value = new CustomValueNode() }],
                                SelectionSet = new SelectionSetNode { Selections = [new FieldNode { Name = "id" }] }
                            }
                        ]
                    }
                }
            ]
        };

        IReadOnlyList<GraphQLError> customErrors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, customDoc);
        Assert.Contains(customErrors, e => e.Message.Contains("differing arguments", StringComparison.Ordinal));

        DocumentNode deepArgDoc = Parser.Parse("""
            {
              user(tags: [[["a"]]]) { id }
              user(tags: [[["a"]]]) { id }
            }
            """);
        ValidationContext shallowContext = new(schema, deepArgDoc, new ExecutionLimits(maxValueDepth: 2));
        new OverlappingFieldsCanBeMergedRule().Validate(shallowContext);
        GraphQLError depthErr = Assert.Single(shallowContext.Errors);
        Assert.Equal("Value exceeds maximum nesting depth of 2.", depthErr.Message);
    }

    [Fact]
    public void Validate_DuplicateKeysInArgumentsOrObjectsWithSameCount_StillDetectConflict()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            {
              dupArg: user(id: "1", flag: true) { id }
              dupArg: user(id: "1", id: "1") { id }
              dupObj: user(filter: { a: 1, b: 2 }) { id }
              dupObj: user(filter: { a: 1, a: 1 }) { id }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Contains("differing arguments", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_CrossSelectionSetConflictsAndSymmetricPairDeduplication_ReportsEachConflictOnce()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            query Q1 {
              ...F1
              ...F2
            }
            query Q2 {
              ...F2
              ...F1
            }
            fragment F1 on Query {
              user(id: "1") {
                x: name
              }
            }
            fragment F2 on Query {
              user(id: "1") {
                x: title
              }
            }
            fragment Unused on Query {
              user(id: "1") {
                id
              }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        GraphQLError error = Assert.Single(errors);
        Assert.Contains("Fields 'x' conflict because 'title' and 'name' are different fields.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_FragmentSpreadCyclesAndDepthLimit_TerminateSafely()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            {
              ...A
              user(id: "1") {
                userField: id
              }
            }
            fragment A on Query {
              ...A
              ... on Query {
                ...Missing
              }
            }
            """);

        ValidationContext context = new(schema, doc, new ExecutionLimits(maxExpandedDepth: 1));
        new OverlappingFieldsCanBeMergedRule().Validate(context);

        Assert.Empty(context.Errors);
    }

    [Fact]
    public void Validate_UnionParentOverlapUntypedInlineAndNodePairDeduplication_CoversRemainingBranches()
    {
        Schema schema = CreateMergeSchema();
        DocumentNode doc = Parser.Parse("""
            query Q1 {
              ...F1
              ...F2
              user(id: "1") {
                ... {
                  id
                }
              }
              search {
                x: id
                ... on User {
                  x: name
                }
                ... on UserOrProfile {
                  y: id
                }
              }
            }
            query Q2 {
              ...F2
              ...F1
            }
            query Q3 {
              ...F1
              ...F2
            }
            fragment F1 on Query {
              a: user(id: "1") { id }
            }
            fragment F2 on Query {
              a: userOrProfile { ... on User { id } }
            }
            """);

        IReadOnlyList<GraphQLError> errors = new ValidationEngine([new OverlappingFieldsCanBeMergedRule()]).Validate(schema, doc);

        Assert.Contains(errors, e => e.Message.Contains("Fields 'a' conflict", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains("Fields 'x' conflict", StringComparison.Ordinal));
    }
}
