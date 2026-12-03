using System.Globalization;
using System.Text;
using FsCheck.Xunit;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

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
        GqlSchema schema = builder.Query("Query", q => q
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
    public bool Execute_DirectivesAliasesAndFragments_MatchesPredictedResponseKeysAndHazelnutQlEngineFacade(int seed)
    {
        Random rng = new(seed);
        bool skipA = rng.Next(2) == 0;
        bool includeB = rng.Next(2) == 0;
        bool useAliasC = rng.Next(2) == 0;
        int aCalls = 0;
        int bCalls = 0;

        GqlSchema schema = SchemaBuilder.Create()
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
        ExecutionResult hazelnutResult = new HazelnutQlEngine().ExecuteAsync(schema, query, variables).GetAwaiter().GetResult();

        if (graphQlResult.HasErrors || hazelnutResult.HasErrors || graphQlResult.Data is null || hazelnutResult.Data is null)
        {
            return false;
        }

        bool expectA = !skipA;
        bool expectB = includeB;
        string keyC = useAliasC ? "aliasedC" : "c";

        return graphQlResult.Data.ContainsKey("a") == expectA
            && hazelnutResult.Data.ContainsKey("a") == expectA
            && graphQlResult.Data.ContainsKey("b") == expectB
            && hazelnutResult.Data.ContainsKey("b") == expectB
            && Equals(graphQlResult.Data[keyC], 30)
            && Equals(hazelnutResult.Data[keyC], 30)
            && aCalls == (expectA ? 2 : 0)
            && bCalls == (expectB ? 2 : 0);
    }

    [Property(MaxTest = 60)]
    public bool Execute_NullBubblingChain_BubblesStrictlyToNearestNullableAncestorWithExactErrorPath(int seed)
    {
        Random rng = new(seed);
        int depth = rng.Next(1, 6);
        bool throwAtLeaf = rng.Next(2) == 0;
        bool[] nonNullFlags = new bool[depth];
        for (int i = 0; i < depth; i++)
        {
            nonNullFlags[i] = i == depth - 1 || rng.Next(2) == 0;
        }

        ObjectType currentType = new ObjectType($"Level{depth}");
        currentType.AddField(new FieldDefinition(
            "leaf",
            ScalarTypes.String.NonNull(),
            _ => throwAtLeaf
                ? throw new InvalidOperationException("LeafFault")
                : ValueTask.FromResult<object?>(null)));

        for (int i = depth - 1; i >= 1; i--)
        {
            IGraphQLType fieldType = nonNullFlags[i] ? currentType.NonNull() : currentType;
            ObjectType parent = new ObjectType($"Level{i}");
            parent.AddField(new FieldDefinition($"n{i}", fieldType, _ => ValueTask.FromResult<object?>(new object())));
            currentType = parent;
        }

        IGraphQLType rootFieldType = nonNullFlags[0] ? currentType.NonNull() : currentType;
        ObjectType query = new ObjectType("Query")
            .AddField(new FieldDefinition("n0", rootFieldType, _ => ValueTask.FromResult<object?>(new object())));
        GqlSchema schema = new(query);

        StringBuilder sb = new();
        sb.Append("{ n0 ");
        for (int i = 1; i < depth; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{{ n{i} ");
        }

        sb.Append("{ leaf }");
        for (int i = 1; i < depth; i++)
        {
            sb.Append(" }");
        }

        sb.Append(" }");

        ExecutionResult result = new GraphQLEngine().ExecuteAsync(schema, sb.ToString()).GetAwaiter().GetResult();
        if (!result.HasErrors || result.Errors.Count != 1)
        {
            return false;
        }

        object[] expectedPath = new object[depth + 1];
        for (int i = 0; i < depth; i++)
        {
            expectedPath[i] = $"n{i}";
        }

        expectedPath[depth] = "leaf";
        if (result.Errors[0].Path is null || !result.Errors[0].Path!.SequenceEqual(expectedPath))
        {
            return false;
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
            return result.Data is null;
        }

        if (result.Data is null)
        {
            return false;
        }

        IReadOnlyDictionary<string, object?>? cursor = result.Data;
        for (int i = 0; i < lastNullableIndex; i++)
        {
            if (cursor is null || cursor[$"n{i}"] is not IReadOnlyDictionary<string, object?> next)
            {
                return false;
            }

            cursor = next;
        }

        return cursor is not null && cursor.TryGetValue($"n{lastNullableIndex}", out object? bubbled) && bubbled is null;
    }
}
