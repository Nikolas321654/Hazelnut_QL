using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Tests.Properties;

public class EnginePropertyTests
{
    [Property(MaxTest = 40)]
    public Property OutputDictionary_MirrorsAstSelectionKeys(PositiveInt depthGen, bool includeAlias)
    {
        var depth = (depthGen.Get % 6) + 1;
        var builder = SchemaBuilder.Create();

        var leafType = builder.Object("Leaf", t => t
            .Field("value", ScalarTypes.Int.NonNull(), _ => 42));

        var nodeType = builder.Object("Node", t => t
            .Field("id", ScalarTypes.ID.NonNull(), _ => "n")
            .Field("leaf", leafType.NonNull(), _ => new object()));

        // Self-recursive Node -> child: Node
        nodeType.AddField(new FieldDefinition("child", nodeType, _ => ValueTask.FromResult<object?>(new object())));

        var schema = builder.Query("Query", q => q
            .Field("root", nodeType.NonNull(), _ => new object()))
            .Build();

        var leafKey = includeAlias ? "aliasedValue: value" : "value";
        var inner = $"leaf {{ {leafKey} }}";
        for (var i = 0; i < depth; i++)
        {
            inner = $"id child {{ {inner} }}";
        }

        var query = $"{{ root {{ {inner} }} }}";
        var engine = new GraphQLEngine();
        var result = engine.ExecuteAsync(schema, query).GetAwaiter().GetResult();

        var expectedLeafKey = includeAlias ? "aliasedValue" : "value";
        var current = result.Data?["root"] as IReadOnlyDictionary<string, object?>;
        var valid = !result.HasErrors && current is not null;

        for (var i = 0; i < depth && valid; i++)
        {
            valid = current!.ContainsKey("id") && current["child"] is IReadOnlyDictionary<string, object?>;
            current = current["child"] as IReadOnlyDictionary<string, object?>;
        }

        var leafDict = current?["leaf"] as IReadOnlyDictionary<string, object?>;
        valid = valid && leafDict is not null && leafDict.TryGetValue(expectedLeafKey, out var val) && Equals(val, 42);

        return valid.ToProperty();
    }

    [Fact]
    public void Validator_HandlesExtremeNestingDepthWithoutStackOverflow()
    {
        var builder = SchemaBuilder.Create();
        var nodeType = builder.Object("Node", t => t.Field("id", ScalarTypes.ID));
        nodeType.AddField(new FieldDefinition("next", nodeType));
        var schema = builder.Query("Query", q => q.Field("root", nodeType)).Build();

        // Build an AST directly with 300 nested levels (exceeding ValidationContext.DefaultMaxDepth = 256).
        SelectionSetNode current = new()
        {
            Selections = [new FieldNode { Name = "id" }]
        };

        for (var i = 0; i < 300; i++)
        {
            current = new SelectionSetNode
            {
                Selections = [new FieldNode { Name = "next", SelectionSet = current }]
            };
        }

        var doc = new DocumentNode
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

        var errors = new ValidationEngine().Validate(schema, doc);
        Assert.Contains(errors, e => e.Message.Contains("maximum validation nesting depth", StringComparison.OrdinalIgnoreCase));
    }
}
