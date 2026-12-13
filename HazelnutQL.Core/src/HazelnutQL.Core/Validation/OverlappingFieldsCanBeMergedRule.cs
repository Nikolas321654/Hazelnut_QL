using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Validation;

public class OverlappingFieldsCanBeMergedRule : IValidationRule
{
    private readonly record struct FieldEntry(IGraphQLType? ParentType, FieldNode Field, FieldDefinition? FieldDef);

    private sealed class SelectionSetCacheKeyComparer : IEqualityComparer<(SelectionSetNode Set, IGraphQLType? ParentType)>
    {
        public static readonly SelectionSetCacheKeyComparer Instance = new();

        public bool Equals((SelectionSetNode Set, IGraphQLType? ParentType) x, (SelectionSetNode Set, IGraphQLType? ParentType) y) =>
            ReferenceEquals(x.Set, y.Set) && ReferenceEquals(x.ParentType, y.ParentType);

        public int GetHashCode((SelectionSetNode Set, IGraphQLType? ParentType) obj) =>
            HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Set),
                obj.ParentType is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.ParentType));
    }

    private sealed class WorkState(ValidationContext context)
    {
        private readonly Dictionary<object, int> _nodeIds = new(ReferenceEqualityComparer.Instance);
        private int _nextId;

        private bool _budgetExceeded;

        public ValidationContext Context { get; } = context;

        public int WorkCount { get; private set; }

        public bool Aborted => _budgetExceeded || Context.ShouldAbortValidation;

        public HashSet<(int First, int Second)> ReportedPairs { get; } = [];

        // Value: true if already compared with areMutuallyExclusive == false; false if only compared with areMutuallyExclusive == true.
        public Dictionary<(int First, int Second), bool> ComparedSubSets { get; } = [];

        public HashSet<SelectionSetNode> ValidatedSets { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<(SelectionSetNode Set, IGraphQLType? ParentType), Dictionary<string, List<FieldEntry>>> FieldMapCache { get; } =
            new(SelectionSetCacheKeyComparer.Instance);

        public bool ConsumeWork(SourceLocation location)
        {
            if (Aborted)
            {
                return false;
            }

            WorkCount++;
            if (WorkCount > Context.Limits.MaxValidationWork)
            {
                _budgetExceeded = true;
                Context.ReportError("Validation aborted: query exceeds maximum validation complexity budget.", location);
                Context.AbortValidation();
                return false;
            }

            return true;
        }

        public (int First, int Second) CanonicalPair(object a, object b)
        {
            int idA = GetId(a);
            int idB = GetId(b);
            return idA <= idB ? (idA, idB) : (idB, idA);
        }

        private int GetId(object node)
        {
            if (!_nodeIds.TryGetValue(node, out int id))
            {
                id = _nextId++;
                _nodeIds[node] = id;
            }

            return id;
        }
    }

    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        WorkState state = new(context);

        foreach (IDefinitionNode definition in context.Document.Definitions)
        {
            if (state.Aborted)
            {
                break;
            }

            switch (definition)
            {
                case OperationDefinitionNode op:
                    {
                        ObjectType? rootType = op.Operation == OperationType.Query
                            ? context.Schema.Query
                            : context.Schema.Mutation;
                        FindConflictsWithinSelectionSet(op.SelectionSet, rootType, state);
                        break;
                    }

                case FragmentDefinitionNode frag:
                    {
                        IGraphQLType? fragType = context.Schema.GetType(frag.TypeCondition.Name);
                        FindConflictsWithinSelectionSet(frag.SelectionSet, fragType, state);
                        break;
                    }
            }
        }

        context.LastValidationWorkCount = state.WorkCount;
    }

    private static void FindConflictsWithinSelectionSet(
        SelectionSetNode selectionSet,
        IGraphQLType? parentType,
        WorkState state)
    {
        if (state.Aborted || !state.ValidatedSets.Add(selectionSet))
        {
            return;
        }

        Dictionary<string, List<FieldEntry>> fieldMap = CollectFieldsAndFragments(selectionSet, parentType, state);
        if (state.Aborted)
        {
            return;
        }

        foreach ((string responseKey, List<FieldEntry> entries) in fieldMap)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (state.Aborted)
                {
                    return;
                }

                FieldEntry entryA = entries[i];
                if (entryA.Field.SelectionSet is not null)
                {
                    FindConflictsWithinSelectionSet(entryA.Field.SelectionSet, entryA.FieldDef?.Type, state);
                }

                for (int j = i + 1; j < entries.Count; j++)
                {
                    if (state.Aborted)
                    {
                        return;
                    }

                    FindConflictBetweenFields(responseKey, entryA, entries[j], areMutuallyExclusive: false, state);
                }
            }
        }
    }

    private static void FindConflictsBetweenSelectionSets(
        SelectionSetNode setA,
        IGraphQLType? parentTypeA,
        SelectionSetNode setB,
        IGraphQLType? parentTypeB,
        bool areMutuallyExclusive,
        WorkState state)
    {
        if (state.Aborted || ReferenceEquals(setA, setB))
        {
            return;
        }

        (int, int) key = state.CanonicalPair(setA, setB);
        if (state.ComparedSubSets.TryGetValue(key, out bool comparedNonExclusive)
            && (comparedNonExclusive || areMutuallyExclusive))
        {
            return;
        }

        state.ComparedSubSets[key] = !areMutuallyExclusive;

        Dictionary<string, List<FieldEntry>> mapA = CollectFieldsAndFragments(setA, parentTypeA, state);
        if (state.Aborted)
        {
            return;
        }

        Dictionary<string, List<FieldEntry>> mapB = CollectFieldsAndFragments(setB, parentTypeB, state);
        if (state.Aborted)
        {
            return;
        }

        foreach ((string responseKey, List<FieldEntry> entriesA) in mapA)
        {
            if (!mapB.TryGetValue(responseKey, out List<FieldEntry>? entriesB))
            {
                continue;
            }

            foreach (FieldEntry a in entriesA)
            {
                foreach (FieldEntry b in entriesB)
                {
                    if (state.Aborted)
                    {
                        return;
                    }

                    FindConflictBetweenFields(responseKey, a, b, areMutuallyExclusive, state);
                }
            }
        }
    }

    private static void FindConflictBetweenFields(
        string responseKey,
        FieldEntry entryA,
        FieldEntry entryB,
        bool areMutuallyExclusive,
        WorkState state)
    {
        if (ReferenceEquals(entryA.Field, entryB.Field))
        {
            return;
        }

        if (!state.ConsumeWork(entryB.Field.Location))
        {
            return;
        }

        bool mutuallyExclusive = areMutuallyExclusive || !TypeCompatibility.DoTypesOverlap(entryA.ParentType, entryB.ParentType);

        if (entryA.FieldDef is not null
            && entryB.FieldDef is not null
            && !HaveSameResponseShape(entryA.FieldDef.Type, entryB.FieldDef.Type))
        {
            if (state.ReportedPairs.Add(state.CanonicalPair(entryA.Field, entryB.Field)))
            {
                state.Context.ReportError(
                    $"Fields '{responseKey}' conflict because they return conflicting types '{entryA.FieldDef.Type.Name}' and '{entryB.FieldDef.Type.Name}'. Use different aliases on the fields to fetch both if this was intentional.",
                    entryB.Field.Location);
            }

            return;
        }

        if (!mutuallyExclusive)
        {
            if (!string.Equals(entryA.Field.Name, entryB.Field.Name, StringComparison.Ordinal))
            {
                if (state.ReportedPairs.Add(state.CanonicalPair(entryA.Field, entryB.Field)))
                {
                    state.Context.ReportError(
                        $"Fields '{responseKey}' conflict because '{entryA.Field.Name}' and '{entryB.Field.Name}' are different fields. Use different aliases on the fields to fetch both if this was intentional.",
                        entryB.Field.Location);
                }

                return;
            }

            if (!SameArguments(entryA.Field.Arguments, entryB.Field.Arguments, state))
            {
                if (state.Aborted)
                {
                    return;
                }

                if (state.ReportedPairs.Add(state.CanonicalPair(entryA.Field, entryB.Field)))
                {
                    state.Context.ReportError(
                        $"Fields '{responseKey}' conflict because they have differing arguments. Use different aliases on the fields to fetch both if this was intentional.",
                        entryB.Field.Location);
                }

                return;
            }
        }

        if (entryA.Field.SelectionSet is not null && entryB.Field.SelectionSet is not null)
        {
            FindConflictsBetweenSelectionSets(
                entryA.Field.SelectionSet,
                entryA.FieldDef?.Type,
                entryB.Field.SelectionSet,
                entryB.FieldDef?.Type,
                mutuallyExclusive,
                state);
        }
    }

    private static Dictionary<string, List<FieldEntry>> CollectFieldsAndFragments(
        SelectionSetNode rootSelectionSet,
        IGraphQLType? rootParentType,
        WorkState state)
    {
        if (state.FieldMapCache.TryGetValue((rootSelectionSet, rootParentType), out Dictionary<string, List<FieldEntry>>? cached))
        {
            return cached;
        }

        Dictionary<string, List<FieldEntry>> grouped = new(StringComparer.Ordinal);
        HashSet<string> visitedFragments = new(StringComparer.Ordinal);
        Stack<(SelectionSetNode Set, IGraphQLType? ParentType)> stack = new();
        stack.Push((rootSelectionSet, rootParentType));

        while (stack.Count > 0)
        {
            (SelectionSetNode currentSet, IGraphQLType? parentType) = stack.Pop();
            IGraphQLType? parentNamed = ValidationContext.Unwrap(parentType);
            ObjectType? parentObj = parentNamed as ObjectType;

            foreach (ISelectionNode selection in currentSet.Selections)
            {
                if (!state.ConsumeWork(selection.Location))
                {
                    return grouped;
                }

                switch (selection)
                {
                    case FieldNode field:
                        FieldDefinition? fieldDef = null;
                        if (parentObj is not null)
                        {
                            parentObj.Fields.TryGetValue(field.Name, out fieldDef);
                        }

                        if (!grouped.TryGetValue(field.ResponseKey, out List<FieldEntry>? list))
                        {
                            list = [];
                            grouped[field.ResponseKey] = list;
                        }

                        list.Add(new FieldEntry(parentNamed, field, fieldDef));
                        break;

                    case InlineFragmentNode inline:
                        IGraphQLType? inlineType = inline.TypeCondition is not null
                            ? state.Context.Schema.GetType(inline.TypeCondition.Name)
                            : parentType;
                        stack.Push((inline.SelectionSet, inlineType));
                        break;

                    case FragmentSpreadNode spread:
                        if (!visitedFragments.Add(spread.Name))
                        {
                            continue;
                        }

                        if (state.Context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? frag))
                        {
                            IGraphQLType? fragType = state.Context.Schema.GetType(frag.TypeCondition.Name);
                            stack.Push((frag.SelectionSet, fragType));
                        }

                        break;
                }
            }
        }

        state.FieldMapCache[(rootSelectionSet, rootParentType)] = grouped;
        return grouped;
    }

    private static bool HaveSameResponseShape(IGraphQLType typeA, IGraphQLType typeB)
    {
        while (typeA is NonNullType or ListType || typeB is NonNullType or ListType)
        {
            if (typeA is NonNullType nnA)
            {
                if (typeB is not NonNullType nnB)
                {
                    return false;
                }

                typeA = nnA.InnerType;
                typeB = nnB.InnerType;
                continue;
            }

            if (typeB is NonNullType)
            {
                return false;
            }

            if (typeA is ListType listA)
            {
                if (typeB is not ListType listB)
                {
                    return false;
                }

                typeA = listA.ElementType;
                typeB = listB.ElementType;
                continue;
            }

            return false;
        }

        if (typeA is ScalarType || typeB is ScalarType)
        {
            return ReferenceEquals(typeA, typeB);
        }

        return true;
    }

    private static bool SameArguments(IReadOnlyList<ArgumentNode> argsA, IReadOnlyList<ArgumentNode> argsB, WorkState state)
    {
        if (argsA.Count != argsB.Count)
        {
            return false;
        }

        if (argsA.Count == 0)
        {
            return true;
        }

        Dictionary<string, ValueNode> mapA = new(argsA.Count, StringComparer.Ordinal);
        foreach (ArgumentNode arg in argsA)
        {
            if (!state.ConsumeWork(arg.Location))
            {
                return false;
            }

            mapA[arg.Name] = arg.Value;
        }

        HashSet<string> matchedB = new(argsB.Count, StringComparer.Ordinal);
        foreach (ArgumentNode argB in argsB)
        {
            if (!state.ConsumeWork(argB.Location))
            {
                return false;
            }

            if (!mapA.TryGetValue(argB.Name, out ValueNode? valueA)
                || !matchedB.Add(argB.Name)
                || !AreValuesEqual(valueA, argB.Value, 0, state))
            {
                return false;
            }
        }

        return matchedB.Count == mapA.Count;
    }

    private static bool AreValuesEqual(ValueNode valueA, ValueNode valueB, int depth, WorkState state)
    {
        if (depth > state.Context.Limits.MaxValueDepth)
        {
            state.Context.ReportError($"Value exceeds maximum nesting depth of {state.Context.Limits.MaxValueDepth}.", valueA.Location);
            state.Context.AbortValidation();
            return false;
        }

        if (!state.ConsumeWork(valueA.Location))
        {
            return false;
        }

        if (valueA.GetType() != valueB.GetType())
        {
            return false;
        }

        switch (valueA)
        {
            case VariableNode vA when valueB is VariableNode vB:
                return string.Equals(vA.Name, vB.Name, StringComparison.Ordinal);

            case IntValueNode iA when valueB is IntValueNode iB:
                return string.Equals(iA.Value, iB.Value, StringComparison.Ordinal);

            case FloatValueNode fA when valueB is FloatValueNode fB:
                return string.Equals(fA.Value, fB.Value, StringComparison.Ordinal);

            case StringValueNode sA when valueB is StringValueNode sB:
                return string.Equals(sA.Value, sB.Value, StringComparison.Ordinal);

            case BooleanValueNode bA when valueB is BooleanValueNode bB:
                return bA.Value == bB.Value;

            case NullValueNode when valueB is NullValueNode:
                return true;

            case EnumValueNode eA when valueB is EnumValueNode eB:
                return string.Equals(eA.Value, eB.Value, StringComparison.Ordinal);

            case ListValueNode lA when valueB is ListValueNode lB:
                if (lA.Values.Count != lB.Values.Count)
                {
                    return false;
                }

                for (int i = 0; i < lA.Values.Count; i++)
                {
                    if (!AreValuesEqual(lA.Values[i], lB.Values[i], depth + 1, state))
                    {
                        return false;
                    }
                }

                return true;

            case ObjectValueNode oA when valueB is ObjectValueNode oB:
                if (oA.Fields.Count != oB.Fields.Count)
                {
                    return false;
                }

                Dictionary<string, ValueNode> fieldsA = new(oA.Fields.Count, StringComparer.Ordinal);
                foreach (ObjectFieldNode field in oA.Fields)
                {
                    if (!state.ConsumeWork(field.Location))
                    {
                        return false;
                    }

                    fieldsA[field.Name] = field.Value;
                }

                HashSet<string> matchedFieldsB = new(oB.Fields.Count, StringComparer.Ordinal);
                foreach (ObjectFieldNode fieldB in oB.Fields)
                {
                    if (!state.ConsumeWork(fieldB.Location))
                    {
                        return false;
                    }

                    if (!fieldsA.TryGetValue(fieldB.Name, out ValueNode? fieldValueA)
                        || !matchedFieldsB.Add(fieldB.Name)
                        || !AreValuesEqual(fieldValueA, fieldB.Value, depth + 1, state))
                    {
                        return false;
                    }
                }

                return matchedFieldsB.Count == fieldsA.Count;

            default:
                return false;
        }
    }
}
