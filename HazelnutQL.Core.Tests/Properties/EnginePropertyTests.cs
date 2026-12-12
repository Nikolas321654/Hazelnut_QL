using System.Globalization;
using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Tests.Execution;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Properties;

public class EnginePropertyTests
{
    private sealed record TreeSpec(
        string QueryFragment,
        Dictionary<string, object?> ExpectedNode);

    [Property(MaxTest = 60)]
    public Property OutputDictionary_MirrorsAstSelectionTreeAndKeyOrder(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        SchemaBuilder builder = SchemaBuilder.Create();

        ObjectType leafType = builder.Object("Leaf", t => t
            .Field("value", ScalarTypes.Int.NonNull(), ctx => ctx.Source ?? 42)
            .Field("label", ScalarTypes.String, _ => "lbl"));

        ObjectType nodeType = builder.Object("Node", t => t
            .Field("id", ScalarTypes.ID.NonNull(), ctx => ctx.Source is int i ? $"n{i}" : "n")
            .Field("leaf", leafType.NonNull(), ctx => (ctx.Source is int i ? i * 10 : 42))
            .Field("items", leafType.ListOf(), _ => new object[] { 1, 2 }));

        nodeType.AddField(new FieldDefinition("child", nodeType, ctx =>
            ValueTask.FromResult<object?>(ctx.Source is int i ? i + 1 : 1)));

        Schema schema = builder.Query("Query", q => q
            .Field("root", nodeType.NonNull(), _ => 1))
            .Build();

        int maxDepth = rng.Next(1, 7);
        bool skipFlag = rng.Next(2) == 0;
        bool includeFlag = rng.Next(2) == 0;
        TreeSpec spec = BuildRandomSelection(rng, depth: 0, maxDepth: maxDepth, skipFlag, includeFlag);
        bool usesSkip = spec.QueryFragment.Contains("$skipFlag", StringComparison.Ordinal);
        bool usesInclude = spec.QueryFragment.Contains("$includeFlag", StringComparison.Ordinal);

        List<string> varDefs = [];
        Dictionary<string, object?> variables = new(StringComparer.Ordinal);
        if (usesSkip)
        {
            varDefs.Add("$skipFlag: Boolean!");
            variables["skipFlag"] = skipFlag;
        }

        if (usesInclude)
        {
            varDefs.Add("$includeFlag: Boolean!");
            variables["includeFlag"] = includeFlag;
        }

        string header = varDefs.Count > 0 ? $"query({string.Join(", ", varDefs)}) " : string.Empty;
        string query = $"{header}{{ root {{ {spec.QueryFragment} }} }}";

        Dictionary<string, object?> expectedRoot = new(StringComparer.Ordinal)
        {
            ["root"] = spec.ExpectedNode
        };

        ExecutionResult result = new GraphQLEngine().ExecuteAsync(
            schema,
            query,
            variables)
            .GetAwaiter().GetResult();

        string expectedJson = ExecutionTestAssertions.ToJson(expectedRoot);
        string actualJson = ExecutionTestAssertions.ToJson(result.Data);

        return (!result.HasErrors && actualJson == expectedJson)
            .ToProperty()
            .Classify(maxDepth >= 4, "deep-tree")
            .Classify(skipFlag || !includeFlag, "directive-filtered");
    }

    private static TreeSpec BuildRandomSelection(
        Random rng,
        int depth,
        int maxDepth,
        bool skipFlag = false,
        bool includeFlag = true,
        int counter = 1)
    {
        StringBuilder sb = new();
        Dictionary<string, object?> expected = new(StringComparer.Ordinal);
        int fieldCount = rng.Next(1, 4);
        HashSet<string> usedKeys = new(StringComparer.Ordinal);

        for (int i = 0; i < fieldCount; i++)
        {
            int kind = depth >= maxDepth ? rng.Next(2) : rng.Next(4);
            bool useAlias = rng.Next(2) == 0;
            bool applySkip = rng.Next(4) == 0;
            bool applyInclude = rng.Next(4) == 0;

            string directiveText = (applySkip ? " @skip(if: $skipFlag)" : string.Empty)
                + (applyInclude ? " @include(if: $includeFlag)" : string.Empty);
            bool included = (!applySkip || !skipFlag) && (!applyInclude || includeFlag);

            switch (kind)
            {
                case 0:
                    {
                        string key = useAlias ? $"id_{depth}_{i}" : "id";
                        if (!usedKeys.Add(key))
                        {
                            break;
                        }

                        string aliasPrefix = useAlias ? $"{key}: " : string.Empty;
                        sb.Append(CultureInfo.InvariantCulture, $"{aliasPrefix}id{directiveText} ");
                        if (included)
                        {
                            expected[key] = $"n{counter}";
                        }

                        break;
                    }

                case 1:
                    {
                        string key = useAlias ? $"leaf_{depth}_{i}" : "leaf";
                        if (!usedKeys.Add(key))
                        {
                            break;
                        }

                        string aliasPrefix = useAlias ? $"{key}: " : string.Empty;
                        sb.Append(CultureInfo.InvariantCulture, $"{aliasPrefix}leaf{directiveText} {{ value label }} ");
                        if (included)
                        {
                            expected[key] = new Dictionary<string, object?>(StringComparer.Ordinal)
                            {
                                ["value"] = counter * 10,
                                ["label"] = "lbl"
                            };
                        }

                        break;
                    }

                case 2:
                    {
                        string key = useAlias ? $"items_{depth}_{i}" : "items";
                        if (!usedKeys.Add(key))
                        {
                            break;
                        }

                        string aliasPrefix = useAlias ? $"{key}: " : string.Empty;
                        sb.Append(CultureInfo.InvariantCulture, $"{aliasPrefix}items{directiveText} {{ value }} ");
                        if (included)
                        {
                            expected[key] = new object[]
                            {
                            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = 1 },
                            new Dictionary<string, object?>(StringComparer.Ordinal) { ["value"] = 2 }
                            };
                        }

                        break;
                    }

                default:
                    {
                        string key = useAlias ? $"child_{depth}_{i}" : "child";
                        if (!usedKeys.Add(key))
                        {
                            break;
                        }

                        TreeSpec childSpec = BuildRandomSelection(rng, depth + 1, maxDepth, skipFlag, includeFlag, counter + 1);
                        string aliasPrefix = useAlias ? $"{key}: " : string.Empty;
                        sb.Append(CultureInfo.InvariantCulture, $"{aliasPrefix}child{directiveText} {{ {childSpec.QueryFragment} }} ");
                        if (included)
                        {
                            expected[key] = childSpec.ExpectedNode;
                        }

                        break;
                    }
            }
        }

        if (usedKeys.Count == 0)
        {
            sb.Append("id ");
            expected["id"] = $"n{counter}";
        }

        return new TreeSpec(sb.ToString().TrimEnd(), expected);
    }

    [Fact]
    public void Validator_HandlesExtremeNestingDepthWithoutStackOverflow()
    {
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType nodeType = builder.Object("Node", t => t.Field("id", ScalarTypes.ID));
        nodeType.AddField(new FieldDefinition("next", nodeType));
        Schema schema = builder.Query("Query", q => q.Field("root", nodeType)).Build();

        // Build an AST directly with 300 nested levels (exceeding DefaultMaxExpandedDepth = 256).
        SelectionSetNode current = new()
        {
            Selections = [new FieldNode { Name = "id" }]
        };

        for (int i = 0; i < 300; i++)
        {
            current = new SelectionSetNode
            {
                Selections = [new FieldNode { Name = "next", SelectionSet = current }]
            };
        }

        DocumentNode doc = new()
        {
            Definitions =
            [
                new OperationDefinitionNode
                {
                    Operation = OperationType.Query,
                    SelectionSet = new SelectionSetNode
                    {
                        Selections = [new FieldNode { Name = "root", SelectionSet = current }]
                    }
                }
            ]
        };

        IReadOnlyList<GraphQLError> errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("Query exceeds maximum expanded selection depth of 256.", StringComparison.Ordinal));
    }
}
