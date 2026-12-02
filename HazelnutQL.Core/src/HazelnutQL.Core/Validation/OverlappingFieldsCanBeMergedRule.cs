using System.Runtime.CompilerServices;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Validation;

public class OverlappingFieldsCanBeMergedRule : IValidationRule
{
    private readonly record struct FieldEntry(IGraphQLType? ParentType, FieldNode Field, FieldDefinition? FieldDef);

    private sealed class NodePairComparer : IEqualityComparer<(FieldNode First, FieldNode Second)>
    {
        public static readonly NodePairComparer Instance = new();

        public bool Equals((FieldNode First, FieldNode Second) x, (FieldNode First, FieldNode Second) y)
        {
            return (ReferenceEquals(x.First, y.First) && ReferenceEquals(x.Second, y.Second))
                || (ReferenceEquals(x.First, y.Second) && ReferenceEquals(x.Second, y.First));
        }

        public int GetHashCode((FieldNode First, FieldNode Second) obj)
        {
            int h1 = RuntimeHelpers.GetHashCode(obj.First);
            int h2 = RuntimeHelpers.GetHashCode(obj.Second);
            return unchecked(h1 ^ h2);
        }
    }

    private sealed class SelectionSetPairComparer : IEqualityComparer<(SelectionSetNode First, SelectionSetNode Second)>
    {
        public static readonly SelectionSetPairComparer Instance = new();

        public bool Equals((SelectionSetNode First, SelectionSetNode Second) x, (SelectionSetNode First, SelectionSetNode Second) y)
        {
            return (ReferenceEquals(x.First, y.First) && ReferenceEquals(x.Second, y.Second))
                || (ReferenceEquals(x.First, y.Second) && ReferenceEquals(x.Second, y.First));
        }

        public int GetHashCode((SelectionSetNode First, SelectionSetNode Second) obj)
        {
            int h1 = RuntimeHelpers.GetHashCode(obj.First);
            int h2 = RuntimeHelpers.GetHashCode(obj.Second);
            return unchecked(h1 ^ h2);
        }
    }

    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        HashSet<(FieldNode, FieldNode)> reportedPairs = new(NodePairComparer.Instance);
        HashSet<(SelectionSetNode, SelectionSetNode)> comparedSubSets = new(SelectionSetPairComparer.Instance);
        HashSet<SelectionSetNode> validatedSets = new(ReferenceEqualityComparer.Instance);

        foreach (IDefinitionNode definition in context.Document.Definitions)
        {
            switch (definition)
            {
                case OperationDefinitionNode op:
                {
                    ObjectType? rootType = op.Operation == OperationType.Query
                        ? context.Schema.Query
                        : context.Schema.Mutation;
                    FindConflictsWithinSelectionSet(
                        op.SelectionSet,
                        rootType,
                        context,
                        reportedPairs,
                        comparedSubSets,
                        validatedSets,
                        0);
                    break;
                }

                case FragmentDefinitionNode frag:
                {
                    IGraphQLType? fragType = context.Schema.GetType(frag.TypeCondition.Name);
                    FindConflictsWithinSelectionSet(
                        frag.SelectionSet,
                        fragType,
                        context,
                        reportedPairs,
                        comparedSubSets,
                        validatedSets,
                        0);
                    break;
                }
            }
        }
    }

    private static void FindConflictsWithinSelectionSet(
        SelectionSetNode selectionSet,
        IGraphQLType? parentType,
        ValidationContext context,
        HashSet<(FieldNode, FieldNode)> reportedPairs,
        HashSet<(SelectionSetNode, SelectionSetNode)> comparedSubSets,
        HashSet<SelectionSetNode> validatedSets,
        int depth)
    {
        if (depth > context.MaxDepth || !validatedSets.Add(selectionSet))
        {
            return;
        }

        Dictionary<string, List<FieldEntry>> fieldMap = CollectFieldsAndFragments(selectionSet, parentType, context);

        foreach ((string responseKey, List<FieldEntry> entries) in fieldMap)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                FieldEntry entryA = entries[i];
                if (entryA.Field.SelectionSet is not null)
                {
                    FindConflictsWithinSelectionSet(
                        entryA.Field.SelectionSet,
                        entryA.FieldDef?.Type,
                        context,
                        reportedPairs,
                        comparedSubSets,
                        validatedSets,
                        depth + 1);
                }

                for (int j = i + 1; j < entries.Count; j++)
                {
                    FindConflictBetweenFields(
                        responseKey,
                        entryA,
                        entries[j],
                        context,
                        reportedPairs,
                        comparedSubSets,
                        depth);
                }
            }
        }
    }

    private static void FindConflictsBetweenSelectionSets(
        SelectionSetNode setA,
        IGraphQLType? parentTypeA,
        SelectionSetNode setB,
        IGraphQLType? parentTypeB,
        ValidationContext context,
        HashSet<(FieldNode, FieldNode)> reportedPairs,
        HashSet<(SelectionSetNode, SelectionSetNode)> comparedSubSets,
        int depth)
    {
        if (depth > context.MaxDepth || ReferenceEquals(setA, setB))
        {
            return;
        }

        if (!comparedSubSets.Add((setA, setB)))
        {
            return;
        }

        Dictionary<string, List<FieldEntry>> mapA = CollectFieldsAndFragments(setA, parentTypeA, context);
        Dictionary<string, List<FieldEntry>> mapB = CollectFieldsAndFragments(setB, parentTypeB, context);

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
                    FindConflictBetweenFields(
                        responseKey,
                        a,
                        b,
                        context,
                        reportedPairs,
                        comparedSubSets,
                        depth);
                }
            }
        }
    }

    private static void FindConflictBetweenFields(
        string responseKey,
        FieldEntry entryA,
        FieldEntry entryB,
        ValidationContext context,
        HashSet<(FieldNode, FieldNode)> reportedPairs,
        HashSet<(SelectionSetNode, SelectionSetNode)> comparedSubSets,
        int depth)
    {
        if (ReferenceEquals(entryA.Field, entryB.Field))
        {
            return;
        }

        bool parentsOverlap = ParentsCouldOverlap(entryA.ParentType, entryB.ParentType);

        if (entryA.FieldDef is not null
            && entryB.FieldDef is not null
            && !HaveSameResponseShape(entryA.FieldDef.Type, entryB.FieldDef.Type))
        {
            if (reportedPairs.Add((entryA.Field, entryB.Field)))
            {
                context.ReportError(
                    $"Fields '{responseKey}' conflict because they return conflicting types '{entryA.FieldDef.Type.Name}' and '{entryB.FieldDef.Type.Name}'. Use different aliases on the fields to fetch both if this was intentional.",
                    entryB.Field.Location);
            }

            return;
        }

        if (parentsOverlap)
        {
            if (!string.Equals(entryA.Field.Name, entryB.Field.Name, StringComparison.Ordinal))
            {
                if (reportedPairs.Add((entryA.Field, entryB.Field)))
                {
                    context.ReportError(
                        $"Fields '{responseKey}' conflict because '{entryA.Field.Name}' and '{entryB.Field.Name}' are different fields. Use different aliases on the fields to fetch both if this was intentional.",
                        entryB.Field.Location);
                }

                return;
            }

            if (!SameArguments(entryA.Field.Arguments, entryB.Field.Arguments, context.MaxDepth))
            {
                if (reportedPairs.Add((entryA.Field, entryB.Field)))
                {
                    context.ReportError(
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
                context,
                reportedPairs,
                comparedSubSets,
                depth + 1);
        }
    }

    private static Dictionary<string, List<FieldEntry>> CollectFieldsAndFragments(
        SelectionSetNode rootSelectionSet,
        IGraphQLType? rootParentType,
        ValidationContext context)
    {
        Dictionary<string, List<FieldEntry>> grouped = new(StringComparer.Ordinal);
        HashSet<string> visitedFragments = new(StringComparer.Ordinal);
        Stack<(SelectionSetNode Set, IGraphQLType? ParentType, int Depth)> stack = new();
        stack.Push((rootSelectionSet, rootParentType, 0));

        while (stack.Count > 0)
        {
            (SelectionSetNode currentSet, IGraphQLType? parentType, int depth) = stack.Pop();
            if (depth > context.MaxDepth)
            {
                continue;
            }

            IGraphQLType? parentNamed = ValidationContext.Unwrap(parentType);
            ObjectType? parentObj = parentNamed as ObjectType;

            foreach (ISelectionNode selection in currentSet.Selections)
            {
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
                            ? context.Schema.GetType(inline.TypeCondition.Name)
                            : parentType;
                        stack.Push((inline.SelectionSet, inlineType, depth + 1));
                        break;

                    case FragmentSpreadNode spread:
                        if (!visitedFragments.Add(spread.Name))
                        {
                            continue;
                        }

                        if (context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? frag))
                        {
                            IGraphQLType? fragType = context.Schema.GetType(frag.TypeCondition.Name);
                            stack.Push((frag.SelectionSet, fragType, depth + 1));
                        }

                        break;
                }
            }
        }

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

    private static bool ParentsCouldOverlap(IGraphQLType? parentA, IGraphQLType? parentB)
    {
        IGraphQLType? namedA = ValidationContext.Unwrap(parentA);
        IGraphQLType? namedB = ValidationContext.Unwrap(parentB);

        if (namedA is null || namedB is null || ReferenceEquals(namedA, namedB))
        {
            return true;
        }

        return (namedA, namedB) switch
        {
            (UnionType union, ObjectType obj) => union.Contains(obj),
            (ObjectType obj, UnionType union) => union.Contains(obj),
            (UnionType u1, UnionType u2) => u1.PossibleTypes.Any(u2.Contains),
            _ => false
        };
    }

    private static bool SameArguments(IReadOnlyList<ArgumentNode> argsA, IReadOnlyList<ArgumentNode> argsB, int maxDepth)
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
            mapA[arg.Name] = arg.Value;
        }

        foreach (ArgumentNode argB in argsB)
        {
            if (!mapA.TryGetValue(argB.Name, out ValueNode? valueA) || !AreValuesEqual(valueA, argB.Value, 0, maxDepth))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreValuesEqual(ValueNode valueA, ValueNode valueB, int depth, int maxDepth)
    {
        if (depth > maxDepth)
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
                    if (!AreValuesEqual(lA.Values[i], lB.Values[i], depth + 1, maxDepth))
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
                    fieldsA[field.Name] = field.Value;
                }

                foreach (ObjectFieldNode fieldB in oB.Fields)
                {
                    if (!fieldsA.TryGetValue(fieldB.Name, out ValueNode? fieldValueA)
                        || !AreValuesEqual(fieldValueA, fieldB.Value, depth + 1, maxDepth))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return false;
        }
    }
}
