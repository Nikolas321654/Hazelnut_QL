using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Tests.Properties;

public class SchemaAndAstPropertyTests
{
    private static readonly string[] BuiltInScalarNames = ["Int", "Float", "String", "Boolean", "ID"];

    [Property(MaxTest = 80)]
    public Property Schema_RandomTypeGraph_EnforcesClosureInputRulesBuiltInCollisionsAndFreezing(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        bool expectFailure = false;
        HashSet<string> reachableNames = new(StringComparer.Ordinal);
        foreach (string scalarName in BuiltInScalarNames)
        {
            reachableNames.Add(scalarName);
        }

        List<IGraphQLType> expectedReachableNamedTypes = [];
        List<ObjectType> expectedFrozenObjects = [];
        List<UnionType> expectedFrozenUnions = [];

        ObjectType query = new("Query");
        reachableNames.Add("Query");
        expectedReachableNamedTypes.Add(query);
        expectedFrozenObjects.Add(query);

        int objectCount = rng.Next(1, 4);
        List<ObjectType> customObjects = [];
        for (int i = 0; i < objectCount; i++)
        {
            bool collideWithBuiltIn = rng.Next(8) == 0;
            string name = collideWithBuiltIn
                ? BuiltInScalarNames[rng.Next(BuiltInScalarNames.Length)]
                : $"Obj{i}";

            ObjectType obj = new(name);
            obj.AddField(new FieldDefinition("id", ScalarTypes.ID));
            customObjects.Add(obj);
        }

        ScalarType? customScalar = null;
        if (rng.Next(2) == 0)
        {
            bool collideWithBuiltIn = rng.Next(6) == 0;
            string scalarName = collideWithBuiltIn
                ? BuiltInScalarNames[rng.Next(BuiltInScalarNames.Length)]
                : "CustomScalar";

            customScalar = new ScalarType(scalarName, v => v, v => v);
        }

        UnionType? union = null;
        if (rng.Next(2) == 0)
        {
            union = new UnionType("ResultUnion", _ => customObjects[0]);

            bool makeEmpty = rng.Next(6) == 0;
            if (!makeEmpty)
            {
                int memberCount = rng.Next(1, customObjects.Count + 1);
                for (int i = 0; i < memberCount; i++)
                {
                    union.AddPossibleType(customObjects[i]);
                }
            }
        }

        int fieldCount = rng.Next(1, 5);
        for (int f = 0; f < fieldCount; f++)
        {
            IGraphQLType returnBase = f == 0 && union is not null
                ? union
                : f == 1 && customScalar is not null
                    ? customScalar
                    : customObjects[rng.Next(customObjects.Count)];

            RegisterReachableExpectation(
                returnBase,
                reachableNames,
                expectedReachableNamedTypes,
                expectedFrozenObjects,
                expectedFrozenUnions,
                ref expectFailure);

            IGraphQLType fieldType = WrapRandomly(returnBase, rng);
            List<ArgumentDefinition> args = [];

            if (rng.Next(2) == 0)
            {
                bool useInvalidObjectArg = rng.Next(5) == 0;
                IGraphQLType argBase;
                if (useInvalidObjectArg)
                {
                    argBase = customObjects[rng.Next(customObjects.Count)];
                    expectFailure = true;
                }
                else
                {
                    argBase = customScalar is not null && rng.Next(2) == 0
                        ? customScalar
                        : ScalarTypes.All[rng.Next(ScalarTypes.All.Count)];
                }

                RegisterReachableExpectation(
                    argBase,
                    reachableNames,
                    expectedReachableNamedTypes,
                    expectedFrozenObjects,
                    expectedFrozenUnions,
                    ref expectFailure);

                args.Add(new ArgumentDefinition("arg", WrapRandomly(argBase, rng)));
            }

            query.AddField(new FieldDefinition($"field{f}", fieldType, null, args));
        }

        if (expectFailure)
        {
            try
            {
                _ = new Schema(query);
                return false.ToProperty();
            }
            catch (InvalidOperationException)
            {
                return true.ToProperty().Classify(true, "rejected-invalid-schema");
            }
        }

        Schema schema = new(query);

        foreach (IGraphQLType expectedType in expectedReachableNamedTypes)
        {
            if (!ReferenceEquals(schema.GetType(expectedType.Name), expectedType))
            {
                return false.ToProperty();
            }
        }

        foreach (ScalarType builtIn in ScalarTypes.All)
        {
            if (!ReferenceEquals(schema.GetType(builtIn.Name), builtIn))
            {
                return false.ToProperty();
            }
        }

        foreach (ObjectType frozenObj in expectedFrozenObjects)
        {
            try
            {
                frozenObj.AddField(new FieldDefinition("lateField", ScalarTypes.String));
                return false.ToProperty();
            }
            catch (InvalidOperationException)
            {
                // Expected: registered object types are frozen.
            }
        }

        foreach (UnionType frozenUnion in expectedFrozenUnions)
        {
            try
            {
                frozenUnion.AddPossibleType(new ObjectType("LateMember"));
                return false.ToProperty();
            }
            catch (InvalidOperationException)
            {
                // Expected: registered union types are frozen.
            }
        }

        return true.ToProperty().Classify(false, "rejected-invalid-schema");
    }

    [Property(MaxTest = 80)]
    public Property Schema_ResolveType_MatchesAstTypeSyntaxAndExactDepthLimit(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        ObjectType user = new ObjectType("User").AddField(new FieldDefinition("id", ScalarTypes.ID));
        Schema schema = new(new ObjectType("Query").AddField(new FieldDefinition("user", user)));

        bool useKnownType = rng.Next(4) != 0;
        string baseName = useKnownType
            ? (rng.Next(2) == 0 ? "User" : BuiltInScalarNames[rng.Next(BuiltInScalarNames.Length)])
            : "UnknownType";

        int maxDepth = rng.Next(1, 10);
        int wrapperCount = rng.Next(0, 10);

        TypeNode current = new NamedTypeNode { Name = baseName };
        string expectedPrinted = baseName;
        bool hasAdjacentNonNull = false;

        int listCount = 0;
        for (int i = 0; i < wrapperCount; i++)
        {
            if (rng.Next(2) == 0)
            {
                current = new ListTypeNode { ElementType = current };
                expectedPrinted = $"[{expectedPrinted}]";
                listCount++;
            }
            else
            {
                if (current is NonNullTypeNode)
                {
                    hasAdjacentNonNull = true;
                }

                current = new NonNullTypeNode { InnerType = current };
                expectedPrinted = $"{expectedPrinted}!";
            }
        }

        int totalDepth = listCount + 1;
        bool shouldResolve = useKnownType && !hasAdjacentNonNull && totalDepth <= maxDepth;

        IGraphQLType? resolved = schema.ResolveType(current, maxDepth);
        if (!shouldResolve)
        {
            return (resolved is null).ToProperty().Classify(false, "resolved");
        }

        bool ok = resolved is not null
            && resolved.Name == expectedPrinted
            && resolved.ToString() == expectedPrinted
            && ReferenceEquals(Schema.Unwrap(resolved), schema.GetType(baseName));

        return ok.ToProperty().Classify(true, "resolved");
    }

    [Property(MaxTest = 100)]
    public bool ScalarInt_DoubleCoercion_AcceptsExactlyFinite32BitIntegralValuesInBothDirections(
        NormalFloat normalFloat,
        int intSeed,
        byte modeSelector)
    {
        double candidate = (modeSelector % 5) switch
        {
            0 => intSeed,
            1 => intSeed + 0.5,
            2 => (double)int.MaxValue + 1.0 + Math.Abs(intSeed % 1000),
            3 => (double)int.MinValue - 1.0 - Math.Abs(intSeed % 1000),
            _ => normalFloat.Get
        };

        bool isExpectedValid = double.IsFinite(candidate)
            && candidate == Math.Truncate(candidate)
            && candidate >= int.MinValue
            && candidate <= int.MaxValue;

        bool inputSucceeded = TryCoerceInt(ScalarTypes.Int.ParseValue, candidate, out int inputVal);
        bool outputSucceeded = TryCoerceInt(ScalarTypes.Int.Serialize, candidate, out int outputVal);

        if (isExpectedValid)
        {
            int expected = (int)candidate;
            return inputSucceeded && outputSucceeded && inputVal == expected && outputVal == expected;
        }

        return !inputSucceeded && !outputSucceeded;
    }

    [Property(MaxTest = 80)]
    public Property FieldNode_ResponseKey_EqualsAliasWhenNonNullOtherwiseName(
        NonEmptyString fieldName,
        NonEmptyString aliasGen,
        bool useAlias)
    {
        string? alias = useAlias ? aliasGen.Get : null;
        FieldNode node = new()
        {
            Name = fieldName.Get,
            Alias = alias
        };

        ISelectionNode selection = node;
        string expectedKey = alias ?? fieldName.Get;

        bool ok = node.ResponseKey == expectedKey
            && ReferenceEquals(selection.Directives, node.Directives)
            && selection.Location == node.Location;

        return ok.ToProperty()
            .Classify(alias is null, "null-alias")
            .Classify(alias is not null, "non-null-alias");
    }

    private static void RegisterReachableExpectation(
        IGraphQLType type,
        HashSet<string> reachableNames,
        List<IGraphQLType> expectedReachableNamedTypes,
        List<ObjectType> expectedFrozenObjects,
        List<UnionType> expectedFrozenUnions,
        ref bool expectFailure)
    {
        if (expectedReachableNamedTypes.Any(existing => ReferenceEquals(existing, type))
            || ScalarTypes.All.Any(builtIn => ReferenceEquals(builtIn, type)))
        {
            return;
        }

        if (!reachableNames.Add(type.Name))
        {
            expectFailure = true;
            return;
        }

        expectedReachableNamedTypes.Add(type);

        if (type is ObjectType obj)
        {
            expectedFrozenObjects.Add(obj);
        }
        else if (type is UnionType union)
        {
            if (union.PossibleTypes.Count == 0)
            {
                expectFailure = true;
                return;
            }

            expectedFrozenUnions.Add(union);
            foreach (ObjectType member in union.PossibleTypes)
            {
                RegisterReachableExpectation(
                    member,
                    reachableNames,
                    expectedReachableNamedTypes,
                    expectedFrozenObjects,
                    expectedFrozenUnions,
                    ref expectFailure);
            }
        }
    }

    private static bool TryCoerceInt(Func<object?, object?> coerce, double input, out int result)
    {
        try
        {
            object? coerced = coerce(input);
            if (coerced is int i)
            {
                result = i;
                return true;
            }

            result = 0;
            return false;
        }
        catch (FormatException)
        {
            result = 0;
            return false;
        }
    }

    private static IGraphQLType WrapRandomly(IGraphQLType inner, Random rng)
    {
        IGraphQLType current = inner;
        int steps = rng.Next(0, 4);
        for (int i = 0; i < steps; i++)
        {
            if (current is not NonNullType && rng.Next(2) == 0)
            {
                current = current.NonNull();
            }
            else
            {
                current = current.ListOf();
            }
        }

        return current;
    }
}
