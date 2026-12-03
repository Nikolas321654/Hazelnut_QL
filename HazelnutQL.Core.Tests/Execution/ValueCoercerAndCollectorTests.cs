using System.Collections;
using System.Text.Json;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;
using HazelnutQL.Core.Validation;
using GqlSchema = HazelnutQL.Core.Schema.Schema;

namespace HazelnutQL.Core.Tests.Execution;

public class ValueCoercerAndCollectorTests
{
    private sealed class CustomValueNode : ValueNode;

    private sealed class LegacyHashtable : IDictionary
    {
        private readonly Hashtable _inner = new();

        public object? this[object key] { get => _inner[key]; set => _inner[key] = value; }
        public bool IsFixedSize => _inner.IsFixedSize;
        public bool IsReadOnly => _inner.IsReadOnly;
        public ICollection Keys => _inner.Keys;
        public ICollection Values => _inner.Values;
        public int Count => _inner.Count;
        public bool IsSynchronized => _inner.IsSynchronized;
        public object SyncRoot => _inner.SyncRoot;
        public void Add(object key, object? value) => _inner.Add(key, value);
        public void Clear() => _inner.Clear();
        public bool Contains(object key) => _inner.Contains(key);
        public void CopyTo(Array array, int index) => _inner.CopyTo(array, index);
        public IDictionaryEnumerator GetEnumerator() => _inner.GetEnumerator();
        public void Remove(object key) => _inner.Remove(key);
        IEnumerator IEnumerable.GetEnumerator() => _inner.GetEnumerator();
    }

    private static JsonElement ParseJson(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    [Fact]
    public void ValueCoercer_ResolveTypeNode_ResolvesAndValidatesNulls()
    {
        GqlSchema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Build();

        Assert.Equal("schema", Assert.Throws<ArgumentNullException>(() => ValueCoercer.ResolveTypeNode(null!, new NamedTypeNode { Name = "Int" })).ParamName);
        Assert.Equal("typeNode", Assert.Throws<ArgumentNullException>(() => ValueCoercer.ResolveTypeNode(schema, null!)).ParamName);

        Assert.Same(ScalarTypes.Int, ValueCoercer.ResolveTypeNode(schema, new NamedTypeNode { Name = "Int" }));
        Assert.Null(ValueCoercer.ResolveTypeNode(schema, new NamedTypeNode { Name = "Missing" }));
    }

    [Fact]
    public void ValueCoercer_CoerceRuntimeValue_HandlesJsonListsSingleItemsDictionariesAndErrors()
    {
        ListType intList = ScalarTypes.Int.ListOf();
        ListType stringList = ScalarTypes.String.ListOf();
        ObjectType objType = new("User");

        List<object?> jsonArray = Assert.IsType<List<object?>>(ValueCoercer.CoerceRuntimeValue(intList, ParseJson("[1, 2, null]"), "ids"));
        Assert.Equal([1, 2, null], jsonArray);

        List<object?> jsonSingle = Assert.IsType<List<object?>>(ValueCoercer.CoerceRuntimeValue(intList, ParseJson("42"), "ids"));
        Assert.Equal([42], jsonSingle);

        List<object?> singleString = Assert.IsType<List<object?>>(ValueCoercer.CoerceRuntimeValue(stringList, "abc", "tags"));
        Assert.Equal(["abc"], singleString);

        List<object?> singleInt = Assert.IsType<List<object?>>(ValueCoercer.CoerceRuntimeValue(intList, 7, "ids"));
        Assert.Equal([7], singleInt);

        Assert.Null(ValueCoercer.CoerceRuntimeValue(ScalarTypes.Int, null, "x"));
        Assert.Null(ValueCoercer.CoerceRuntimeValue(ScalarTypes.Int, ParseJson("null"), "x"));

        FormatException nonInputEx = Assert.Throws<FormatException>(() => ValueCoercer.CoerceRuntimeValue(objType, "x", "arg"));
        Assert.Contains("Type 'User' cannot be used as an input type for 'arg'.", nonInputEx.Message, StringComparison.Ordinal);

        Assert.Throws<FormatException>(() =>
            ValueCoercer.CoerceRuntimeValue(ScalarTypes.String.ListOf(), new Dictionary<string, object?> { ["a"] = 1 }, "tags"));
        Assert.Throws<FormatException>(() =>
            ValueCoercer.CoerceRuntimeValue(ScalarTypes.String.ListOf(), new LegacyHashtable(), "tags"));

        ListType deepList = ScalarTypes.Int.ListOf();
        object deepVal = new object[] { 1 };
        for (int i = 0; i < 130; i++)
        {
            deepList = deepList.ListOf();
            deepVal = new object[] { deepVal };
        }

        FormatException depthEx = Assert.Throws<FormatException>(() => ValueCoercer.CoerceRuntimeValue(deepList, deepVal, "deep"));
        Assert.Contains("exceeds maximum nesting depth of 128.", depthEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValueCoercer_TryEvaluateArgumentValue_DistinguishesMissingVsPresentVariable()
    {
        Dictionary<string, object?> emptyVars = new();
        Dictionary<string, object?> nullVars = new() { ["x"] = null };
        VariableNode varNode = new() { Name = "x" };

        bool missing = ValueCoercer.TryEvaluateArgumentValue(varNode, ScalarTypes.Int, emptyVars, "x", out object? missingVal);
        bool presentNull = ValueCoercer.TryEvaluateArgumentValue(varNode, ScalarTypes.Int, nullVars, "x", out object? nullVal);

        Assert.False(missing);
        Assert.Null(missingVal);
        Assert.True(presentNull);
        Assert.Null(nullVal);
    }

    [Fact]
    public void ValueCoercer_EvaluateAstValue_HandlesTypedListsVariablesNullsAndUntypedLiterals()
    {
        Dictionary<string, object?> vars = new() { ["v"] = 99 };

        Assert.Equal(99, ValueCoercer.EvaluateAstValue(new VariableNode { Name = "v" }, null, vars, "v"));
        Assert.Equal(99, ValueCoercer.EvaluateAstValue(new VariableNode { Name = "v" }, ScalarTypes.Int, vars, "v"));
        Assert.Null(ValueCoercer.EvaluateAstValue(new NullValueNode(), ScalarTypes.Int, vars, "v"));

        Assert.Throws<FormatException>(() =>
            ValueCoercer.EvaluateAstValue(new NullValueNode(), ScalarTypes.Int.NonNull(), vars, "v"));

        List<object?> listFromAst = Assert.IsType<List<object?>>(
            ValueCoercer.EvaluateAstValue(
                new ListValueNode { Values = [new IntValueNode { Value = "1" }, new VariableNode { Name = "v" }] },
                ScalarTypes.Int.ListOf(),
                vars,
                "list"));
        Assert.Equal([1, 99], listFromAst);

        List<object?> listFromSingle = Assert.IsType<List<object?>>(
            ValueCoercer.EvaluateAstValue(new IntValueNode { Value = "5" }, ScalarTypes.Int.ListOf().NonNull(), vars, "list"));
        Assert.Equal([5], listFromSingle);

        Assert.Throws<FormatException>(() =>
            ValueCoercer.EvaluateAstValue(new IntValueNode { Value = "5" }, new ObjectType("User"), vars, "bad"));

        // Untyped literal extraction (expectedType: null):
        Assert.Equal(42L, ValueCoercer.EvaluateAstValue(new IntValueNode { Value = "42" }, null, vars, "u"));
        Assert.Equal(1.5, ValueCoercer.EvaluateAstValue(new FloatValueNode { Value = "1.5" }, null, vars, "u"));
        Assert.Equal("hi", ValueCoercer.EvaluateAstValue(new StringValueNode { Value = "hi" }, null, vars, "u"));
        Assert.Equal(true, ValueCoercer.EvaluateAstValue(new BooleanValueNode { Value = true }, null, vars, "u"));
        Assert.Equal("ASC", ValueCoercer.EvaluateAstValue(new EnumValueNode { Value = "ASC" }, null, vars, "u"));
        Assert.Null(ValueCoercer.EvaluateAstValue(new NullValueNode(), null, vars, "u"));

        List<object?> untypedList = Assert.IsType<List<object?>>(
            ValueCoercer.EvaluateAstValue(new ListValueNode { Values = [new IntValueNode { Value = "1" }] }, null, vars, "u"));
        Assert.Equal([1L], untypedList);

        Dictionary<string, object?> untypedObj = Assert.IsType<Dictionary<string, object?>>(
            ValueCoercer.EvaluateAstValue(
                new ObjectValueNode { Fields = [new ObjectFieldNode { Name = "a", Value = new BooleanValueNode { Value = false } }] },
                null,
                vars,
                "u"));
        Assert.Equal(false, untypedObj["a"]);

        Assert.Throws<FormatException>(() =>
            ValueCoercer.EvaluateAstValue(new IntValueNode { Value = "99999999999999999999999" }, null, vars, "u"));
        Assert.Throws<FormatException>(() =>
            ValueCoercer.EvaluateAstValue(new FloatValueNode { Value = "1e400" }, null, vars, "u"));
        Assert.Throws<FormatException>(() =>
            ValueCoercer.EvaluateAstValue(new CustomValueNode(), null, vars, "u"));
    }

    [Fact]
    public void ValueCoercer_EvaluateAstValue_ExceedingMaxValueDepth_ThrowsFormatException()
    {
        ValueNode deepTyped = new IntValueNode { Value = "1" };
        ValueNode deepUntyped = new IntValueNode { Value = "1" };
        IGraphQLType deepListType = ScalarTypes.Int;
        for (int i = 0; i < 130; i++)
        {
            deepTyped = new ListValueNode { Values = [deepTyped] };
            deepUntyped = new ListValueNode { Values = [deepUntyped] };
            deepListType = deepListType.ListOf();
        }

        Assert.Throws<FormatException>(() =>
            ValueCoercer.EvaluateAstValue(deepTyped, deepListType, new Dictionary<string, object?>(), "deepTyped"));
        Assert.Throws<FormatException>(() =>
            ValueCoercer.EvaluateAstValue(deepUntyped, null, new Dictionary<string, object?>(), "deepUntyped"));
    }

    [Fact]
    public void FieldCollector_DepthLimitDirectivesAndFragmentEdgeCases_BehaveAsSpecified()
    {
        GqlSchema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("ping", ScalarTypes.String))
            .Build();
        DocumentNode doc = Parser.Parse("""
            {
              ...F1
              ...F1
              ...Missing
              a: ping @custom @skip
              b: ping @skip(if: false) @include(if: true)
              ... on Query @skip(if: true) {
                skippedInline: ping
              }
              ...FSkipped @skip(if: true)
            }
            fragment F1 on Query {
              fromF1: ping
            }
            fragment FSkipped on Query {
              skippedSpread: ping
            }
            """);

        OperationDefinitionNode op = Assert.IsType<OperationDefinitionNode>(doc.Definitions[0]);
        Dictionary<string, FragmentDefinitionNode> fragments = doc.Definitions
            .OfType<FragmentDefinitionNode>()
            .ToDictionary(f => f.Name, StringComparer.Ordinal);

        Dictionary<string, List<FieldNode>> collected = FieldCollector.CollectFields(
            schema,
            schema.Query,
            op.SelectionSet,
            fragments,
            new Dictionary<string, object?>(),
            new HashSet<string>(StringComparer.Ordinal));

        Assert.True(collected.ContainsKey("fromF1"));
        Assert.True(collected.ContainsKey("a"));
        Assert.True(collected.ContainsKey("b"));
        Assert.False(collected.ContainsKey("skippedInline"));
        Assert.False(collected.ContainsKey("skippedSpread"));

        Assert.Throws<InvalidOperationException>(() => FieldCollector.CollectFields(
            schema,
            schema.Query,
            op.SelectionSet,
            fragments,
            new Dictionary<string, object?>(),
            new HashSet<string>(StringComparer.Ordinal),
            currentDepth: 2,
            maxDepth: 1));
    }

    [Fact]
    public void GraphQLErrorExecutionResultResolveFieldContextAndHazelnutQlEngine_WorkAsContracted()
    {
        Assert.Equal("message", Assert.ThrowsAny<ArgumentException>(() => new GraphQLError("")).ParamName);

        SourceLocation loc = new(2, 3, 5, 10);
        GraphQLError minimal = new("Oops");
        GraphQLError detailed = new("Detailed", [loc], ["user", 0, "name"]);

        Assert.Empty(minimal.Locations);
        Assert.Null(minimal.Path);
        Assert.Equal("Oops", minimal.ToString());
        Assert.Single(detailed.Locations, loc);
        Assert.Equal(["user", 0, "name"], detailed.Path!);
        Assert.Equal("Detailed", detailed.ToString());

        ExecutionResult emptyResult = new();
        Assert.Null(emptyResult.Data);
        Assert.Empty(emptyResult.Errors);
        Assert.False(emptyResult.HasErrors);

        ResolveFieldContext ctx = new();
        Assert.Null(ctx.Source);
        Assert.Empty(ctx.Arguments);
        Assert.Equal(CancellationToken.None, ctx.CancellationToken);
    }

    [Fact]
    public async Task HazelnutQlEngine_DefaultAndCustomConstructors_ExecuteQueries()
    {
        GqlSchema schema = SchemaBuilder.Create()
            .Query("Query", q => q.Field("hello", ScalarTypes.String, _ => "world"))
            .Build();

        HazelnutQlEngine defaultEngine = new();
        HazelnutQlEngine customEngine = new(new ValidationEngine(), new ExecutionEngine());

        ExecutionResult res1 = await defaultEngine.ExecuteAsync(schema, "{ hello }");
        ExecutionResult res2 = await customEngine.ExecuteAsync(schema, "{ hello }");

        Assert.False(res1.HasErrors);
        Assert.Equal("world", res1.Data!["hello"]);
        Assert.False(res2.HasErrors);
        Assert.Equal("world", res2.Data!["hello"]);
    }
}
