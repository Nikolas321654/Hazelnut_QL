using System.Globalization;
using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Tests.Properties;

public class ValidationAndExecutionPropertyTests
{
    [Property(MaxTest = 60)]
    public bool Execute_InvalidDocumentAcrossRuleCategories_HaltsWithNullDataAndZeroResolverCalls(byte categorySelector)
    {
        int resolverCalls = 0;
        SchemaBuilder builder = SchemaBuilder.Create();
        ObjectType user = builder.Object("User", u => u
            .Field("id", ScalarTypes.ID.NonNull(), _ => { resolverCalls++; return "1"; })
            .Field("name", ScalarTypes.String, _ => { resolverCalls++; return "Ann"; }));
        Schema schema = builder.Query("Query", q => q
            .Field("user", user, _ => { resolverCalls++; return new object(); }))
            .Build();

        string invalidQuery = (categorySelector % 6) switch
        {
            0 => "{ user { nonExistent } }",
            1 => "{ user { name { sub } } }",
            2 => "{ user }",
            3 => "{ user { id(arg: $missing) } }",
            4 => "query($unused: Int) { user { id } }",
            _ => "{ user { ...A } } fragment A on User { ...B } fragment B on User { ...A }"
        };

        ExecutionResult result = new GraphQLEngine().ExecuteAsync(schema, invalidQuery).GetAwaiter().GetResult();

        return result.HasErrors && result.Data is null && resolverCalls == 0;
    }

    [Property(MaxTest = 60)]
    public Property Execute_DirectivesAliasesAndFragments_MatchesPredictedResponseKeys(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        bool skipA = rng.Next(2) == 0;
        bool includeB = rng.Next(2) == 0;
        bool useAliasC = rng.Next(2) == 0;
        int aCalls = 0;
        int bCalls = 0;

        Schema schema = SchemaBuilder.Create()
            .Query("Query", q => q
                .Field("a", ScalarTypes.Int, _ => { aCalls++; return 10; })
                .Field("b", ScalarTypes.Int, _ => { bCalls++; return 20; })
                .Field("c", ScalarTypes.Int, _ => 30))
            .Build();

        string aliasPrefixC = useAliasC ? "aliasedC: " : string.Empty;
        string query = $$"""
            query($skipA: Boolean!, $includeB: Boolean!) {
              a @skip(if: $skipA)
              ...FragB
              ... on Query {
                {{aliasPrefixC}}c
              }
            }
            fragment FragB on Query {
              b @include(if: $includeB)
            }
            """;

        Dictionary<string, object?> variables = new()
        {
            ["skipA"] = skipA,
            ["includeB"] = includeB
        };

        ExecutionResult graphQlResult = new GraphQLEngine().ExecuteAsync(schema, query, variables).GetAwaiter().GetResult();

        if (graphQlResult.HasErrors || graphQlResult.Data is null)
        {
            return false.ToProperty();
        }

        bool expectA = !skipA;
        bool expectB = includeB;
        string keyC = useAliasC ? "aliasedC" : "c";

        bool ok = graphQlResult.Data.ContainsKey("a") == expectA
            && graphQlResult.Data.ContainsKey("b") == expectB
            && Equals(graphQlResult.Data[keyC], 30)
            && aCalls == (expectA ? 1 : 0)
            && bCalls == (expectB ? 1 : 0);

        return ok.ToProperty()
            .Classify(skipA, "skipped-a")
            .Classify(includeB, "included-b")
            .Classify(useAliasC, "aliased-c");
    }

    [Property(MaxTest = 80)]
    public Property Execute_NullBubblingChain_BubblesStrictlyToNearestNullableAncestorWithExactErrorPath(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        int depth = rng.Next(1, 6);
        bool throwAtLeaf = rng.Next(2) == 0;
        bool leafIsUnderNullableDirectParent = rng.Next(3) == 0;
        bool useAliasAtLeaf = rng.Next(2) == 0;
        bool[] nonNullFlags = new bool[depth];
        for (int i = 0; i < depth; i++)
        {
            nonNullFlags[i] = i == depth - 1
                ? !leafIsUnderNullableDirectParent
                : rng.Next(2) == 0;
        }

        IGraphQLType leafType = leafIsUnderNullableDirectParent ? ScalarTypes.String : ScalarTypes.String.NonNull();
        ObjectType currentType = new("Level" + depth);
        currentType.AddField(new FieldDefinition(
            "leaf",
            leafType,
            _ => throwAtLeaf
                ? throw new InvalidOperationException("LeafFault")
                : ValueTask.FromResult<object?>(null)));
        currentType.AddField(new FieldDefinition("sibling", ScalarTypes.String, _ => ValueTask.FromResult<object?>("ok")));

        for (int i = depth - 1; i >= 1; i--)
        {
            IGraphQLType fieldType = nonNullFlags[i] ? currentType.NonNull() : currentType;
            ObjectType parent = new($"Level{i}");
            parent.AddField(new FieldDefinition($"n{i}", fieldType, _ => ValueTask.FromResult<object?>(new object())));
            currentType = parent;
        }

        IGraphQLType rootFieldType = nonNullFlags[0] ? currentType.NonNull() : currentType;
        ObjectType query = new ObjectType("Query")
            .AddField(new FieldDefinition("n0", rootFieldType, _ => ValueTask.FromResult<object?>(new object())))
            .AddField(new FieldDefinition("rootSibling", ScalarTypes.String, _ => ValueTask.FromResult<object?>("alive")));
        Schema schema = new(query);

        string leafSelection = useAliasAtLeaf ? "aliasedLeaf: leaf" : "leaf";
        string leafKey = useAliasAtLeaf ? "aliasedLeaf" : "leaf";

        StringBuilder sb = new();
        sb.Append("{ rootSibling n0 ");
        for (int i = 1; i < depth; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{{ n{i} ");
        }

        sb.Append(CultureInfo.InvariantCulture, $"{{ sibling {leafSelection} }}");
        for (int i = 1; i < depth; i++)
        {
            sb.Append(" }");
        }

        sb.Append(" }");

        ExecutionResult result = new GraphQLEngine().ExecuteAsync(schema, sb.ToString()).GetAwaiter().GetResult();

        // A nullable leaf returning null without throwing produces no error.
        if (leafIsUnderNullableDirectParent && !throwAtLeaf)
        {
            bool noErrOk = !result.HasErrors && result.Data is not null && Equals(result.Data["rootSibling"], "alive");
            return noErrOk.ToProperty().Classify(true, "nullable-leaf-null");
        }

        if (!result.HasErrors || result.Errors.Count != 1)
        {
            return false.ToProperty();
        }

        object[] expectedPath = new object[depth + 1];
        for (int i = 0; i < depth; i++)
        {
            expectedPath[i] = $"n{i}";
        }

        expectedPath[depth] = leafKey;
        if (result.Errors[0].Path is null || !result.Errors[0].Path!.SequenceEqual(expectedPath))
        {
            return false.ToProperty();
        }

        int lastNullableIndex = -1;
        for (int i = depth - 1; i >= 0; i--)
        {
            if (!nonNullFlags[i])
            {
                lastNullableIndex = i;
                break;
            }
        }

        if (lastNullableIndex == -1)
        {
            return (result.Data is null).ToProperty().Classify(true, "bubbled-to-root");
        }

        if (result.Data is null || !Equals(result.Data["rootSibling"], "alive"))
        {
            return false.ToProperty();
        }

        IReadOnlyDictionary<string, object?>? cursor = result.Data;
        for (int i = 0; i < lastNullableIndex; i++)
        {
            if (cursor is null || cursor[$"n{i}"] is not IReadOnlyDictionary<string, object?> next)
            {
                return false.ToProperty();
            }

            cursor = next;
        }

        bool bubbledOk;
        if (leafIsUnderNullableDirectParent)
        {
            bubbledOk = cursor is not null
                && cursor[$"n{lastNullableIndex}"] is IReadOnlyDictionary<string, object?> leafParent
                && Equals(leafParent["sibling"], "ok")
                && leafParent.TryGetValue(leafKey, out object? leafVal)
                && leafVal is null;
        }
        else
        {
            bubbledOk = cursor is not null
                && cursor.TryGetValue($"n{lastNullableIndex}", out object? bubbled)
                && bubbled is null;
        }

        return bubbledOk.ToProperty()
            .Classify(leafIsUnderNullableDirectParent, "nullable-direct-parent")
            .Classify(useAliasAtLeaf, "aliased-leaf");
    }
}
