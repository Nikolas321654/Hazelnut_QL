using System.Runtime.CompilerServices;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Validation;

internal static class ExpandedDepthValidator
{
    private readonly record struct SelectionSetSummary(int ImmediateSpreadDelta, int PathSubtreeDelta);

    private enum EdgeKind
    {
        Root,
        Field,
        InlineFragment,
        FragmentSpread
    }

    private sealed class SelectionSetCacheKeyComparer : IEqualityComparer<(SelectionSetNode Set, IGraphQLType? ParentType)>
    {
        public static readonly SelectionSetCacheKeyComparer Instance = new();

        public bool Equals((SelectionSetNode Set, IGraphQLType? ParentType) x, (SelectionSetNode Set, IGraphQLType? ParentType) y) =>
            ReferenceEquals(x.Set, y.Set) && ReferenceEquals(x.ParentType, y.ParentType);

        public int GetHashCode((SelectionSetNode Set, IGraphQLType? ParentType) obj) =>
            HashCode.Combine(
                RuntimeHelpers.GetHashCode(obj.Set),
                obj.ParentType is null ? 0 : RuntimeHelpers.GetHashCode(obj.ParentType));
    }

    private sealed class SummaryFrame(
        SelectionSetNode selectionSet,
        IGraphQLType? parentType,
        EdgeKind edgeKind,
        int fieldStep,
        string? fragmentName)
    {
        public SelectionSetNode SelectionSet { get; } = selectionSet;
        public IGraphQLType? ParentType { get; } = parentType;
        public EdgeKind EdgeKind { get; } = edgeKind;
        public int FieldStep { get; } = fieldStep;
        public string? FragmentName { get; } = fragmentName;
        public int NextIndex { get; set; }
        public int MaxImmediateSpreadDelta { get; set; }
        public int MaxPathSubtreeDelta { get; set; }
    }

    private sealed class LocateFrame(
        SelectionSetNode selectionSet,
        IGraphQLType? parentType,
        int pathDepth,
        int spreadDepth,
        string? fragmentName)
    {
        public SelectionSetNode SelectionSet { get; } = selectionSet;
        public IGraphQLType? ParentType { get; } = parentType;
        public int PathDepth { get; } = pathDepth;
        public int SpreadDepth { get; } = spreadDepth;
        public string? FragmentName { get; } = fragmentName;
        public int NextIndex { get; set; }
    }

    public static bool Validate(ValidationContext context)
    {
        int maxDepth = context.Limits.MaxExpandedDepth;
        Dictionary<(SelectionSetNode Set, IGraphQLType? ParentType), SelectionSetSummary> summaryCache =
            new(SelectionSetCacheKeyComparer.Instance);
        HashSet<string> activeFragments = new(StringComparer.Ordinal);

        foreach (IDefinitionNode definition in context.Document.Definitions)
        {
            switch (definition)
            {
                case OperationDefinitionNode op:
                    {
                        ObjectType? rootType = op.Operation == OperationType.Query
                            ? context.Schema.Query
                            : context.Schema.Mutation;
                        SelectionSetSummary summary = GetOrComputeSummary(
                            op.SelectionSet,
                            rootType,
                            maxDepth,
                            context,
                            summaryCache,
                            activeFragments);
                        if (ExceedsLimit(summary, pathDepth: 0, spreadDepth: 0, maxDepth))
                        {
                            ReportFirstViolation(
                                op.SelectionSet,
                                rootType,
                                maxDepth,
                                context,
                                summaryCache);
                            return false;
                        }

                        break;
                    }

                case FragmentDefinitionNode frag:
                    {
                        IGraphQLType? fragType = context.Schema.GetType(frag.TypeCondition.Name);
                        activeFragments.Add(frag.Name);
                        SelectionSetSummary summary = GetOrComputeSummary(
                            frag.SelectionSet,
                            fragType,
                            maxDepth,
                            context,
                            summaryCache,
                            activeFragments,
                            frag.Name);
                        activeFragments.Remove(frag.Name);
                        if (ExceedsLimit(summary, pathDepth: 0, spreadDepth: 0, maxDepth))
                        {
                            ReportFirstViolation(
                                frag.SelectionSet,
                                fragType,
                                maxDepth,
                                context,
                                summaryCache,
                                frag.Name);
                            return false;
                        }

                        break;
                    }
            }
        }

        return true;
    }

    private static SelectionSetSummary GetOrComputeSummary(
        SelectionSetNode rootSelectionSet,
        IGraphQLType? rootParentType,
        int maxDepth,
        ValidationContext context,
        Dictionary<(SelectionSetNode Set, IGraphQLType? ParentType), SelectionSetSummary> summaryCache,
        HashSet<string> activeFragments,
        string? rootFragmentName = null)
    {
        if (summaryCache.TryGetValue((rootSelectionSet, rootParentType), out SelectionSetSummary cachedRoot))
        {
            return cachedRoot;
        }

        int cap = maxDepth + 1;
        Stack<SummaryFrame> stack = new();
        stack.Push(new SummaryFrame(rootSelectionSet, rootParentType, EdgeKind.Root, 0, rootFragmentName));
        SelectionSetSummary rootSummary = default;

        while (stack.Count > 0)
        {
            SummaryFrame frame = stack.Peek();
            IReadOnlyList<ISelectionNode> selections = frame.SelectionSet.Selections;

            if (frame.NextIndex >= selections.Count)
            {
                SelectionSetSummary completed = new(frame.MaxImmediateSpreadDelta, frame.MaxPathSubtreeDelta);
                summaryCache[(frame.SelectionSet, frame.ParentType)] = completed;
                if (frame.FragmentName is not null)
                {
                    activeFragments.Remove(frame.FragmentName);
                }

                stack.Pop();
                if (stack.Count == 0)
                {
                    rootSummary = completed;
                }
                else
                {
                    CombineSummary(stack.Peek(), frame.EdgeKind, frame.FieldStep, completed, cap);
                }

                continue;
            }

            ISelectionNode selection = selections[frame.NextIndex++];
            IGraphQLType? parentNamed = ValidationContext.Unwrap(frame.ParentType);

            switch (selection)
            {
                case FieldNode field:
                    {
                        if (field.SelectionSet is null)
                        {
                            break;
                        }

                        FieldDefinition? fieldDef = null;
                        if (parentNamed is ObjectType obj)
                        {
                            obj.Fields.TryGetValue(field.Name, out fieldDef);
                        }

                        int step = ClampAdd(1, CountListWrappers(fieldDef?.Type), cap);
                        if (summaryCache.TryGetValue((field.SelectionSet, fieldDef?.Type), out SelectionSetSummary childSummary))
                        {
                            CombineSummary(frame, EdgeKind.Field, step, childSummary, cap);
                        }
                        else
                        {
                            stack.Push(new SummaryFrame(field.SelectionSet, fieldDef?.Type, EdgeKind.Field, step, null));
                        }

                        break;
                    }

                case InlineFragmentNode inline:
                    {
                        IGraphQLType? nextType = inline.TypeCondition is not null
                            ? context.Schema.GetType(inline.TypeCondition.Name)
                            : frame.ParentType;
                        if (summaryCache.TryGetValue((inline.SelectionSet, nextType), out SelectionSetSummary childSummary))
                        {
                            CombineSummary(frame, EdgeKind.InlineFragment, 0, childSummary, cap);
                        }
                        else
                        {
                            stack.Push(new SummaryFrame(inline.SelectionSet, nextType, EdgeKind.InlineFragment, 0, null));
                        }

                        break;
                    }

                case FragmentSpreadNode spread:
                    {
                        if (!context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? target))
                        {
                            frame.MaxImmediateSpreadDelta = Math.Max(frame.MaxImmediateSpreadDelta, 1);
                            break;
                        }

                        IGraphQLType? fragType = context.Schema.GetType(target.TypeCondition.Name);
                        if (summaryCache.TryGetValue((target.SelectionSet, fragType), out SelectionSetSummary childSummary))
                        {
                            CombineSummary(frame, EdgeKind.FragmentSpread, 0, childSummary, cap);
                        }
                        else if (!activeFragments.Add(target.Name))
                        {
                            frame.MaxImmediateSpreadDelta = Math.Max(frame.MaxImmediateSpreadDelta, 1);
                        }
                        else
                        {
                            stack.Push(new SummaryFrame(target.SelectionSet, fragType, EdgeKind.FragmentSpread, 0, target.Name));
                        }

                        break;
                    }
            }
        }

        return rootSummary;
    }

    private static void CombineSummary(
        SummaryFrame parent,
        EdgeKind edgeKind,
        int fieldStep,
        SelectionSetSummary child,
        int cap)
    {
        if (edgeKind == EdgeKind.Field)
        {
            int subtree = ClampAdd(fieldStep, Math.Max(child.ImmediateSpreadDelta, child.PathSubtreeDelta), cap);
            parent.MaxPathSubtreeDelta = Math.Max(parent.MaxPathSubtreeDelta, subtree);
            return;
        }

        parent.MaxImmediateSpreadDelta = Math.Max(parent.MaxImmediateSpreadDelta, ClampAdd(1, child.ImmediateSpreadDelta, cap));
        parent.MaxPathSubtreeDelta = Math.Max(parent.MaxPathSubtreeDelta, child.PathSubtreeDelta);
    }

    private static bool ExceedsLimit(SelectionSetSummary summary, int pathDepth, int spreadDepth, int maxDepth) =>
        pathDepth + spreadDepth + summary.ImmediateSpreadDelta > maxDepth
        || pathDepth + summary.PathSubtreeDelta > maxDepth;

    private static void ReportFirstViolation(
        SelectionSetNode rootSelectionSet,
        IGraphQLType? rootParentType,
        int maxDepth,
        ValidationContext context,
        Dictionary<(SelectionSetNode Set, IGraphQLType? ParentType), SelectionSetSummary> summaryCache,
        string? rootFragmentName = null)
    {
        HashSet<string> activeFragments = new(StringComparer.Ordinal);
        if (rootFragmentName is not null)
        {
            activeFragments.Add(rootFragmentName);
        }

        Stack<LocateFrame> stack = new();
        stack.Push(new LocateFrame(rootSelectionSet, rootParentType, 0, 0, rootFragmentName));

        while (stack.Count > 0)
        {
            LocateFrame frame = stack.Peek();
            IReadOnlyList<ISelectionNode> selections = frame.SelectionSet.Selections;

            if (frame.NextIndex >= selections.Count)
            {
                stack.Pop();
                if (frame.FragmentName is not null)
                {
                    activeFragments.Remove(frame.FragmentName);
                }

                continue;
            }

            ISelectionNode selection = selections[frame.NextIndex++];
            IGraphQLType? parentNamed = ValidationContext.Unwrap(frame.ParentType);

            switch (selection)
            {
                case FieldNode field:
                    {
                        if (field.SelectionSet is null)
                        {
                            break;
                        }

                        FieldDefinition? fieldDef = null;
                        if (parentNamed is ObjectType obj)
                        {
                            obj.Fields.TryGetValue(field.Name, out fieldDef);
                        }

                        int nextPathDepth = ClampAdd(frame.PathDepth, 1 + CountListWrappers(fieldDef?.Type), maxDepth + 1);
                        if (nextPathDepth > maxDepth)
                        {
                            ReportLimitExceeded(context, maxDepth, field.SelectionSet.Location);
                            return;
                        }

                        if (summaryCache.TryGetValue((field.SelectionSet, fieldDef?.Type), out SelectionSetSummary childSummary)
                            && ExceedsLimit(childSummary, nextPathDepth, spreadDepth: 0, maxDepth))
                        {
                            stack.Push(new LocateFrame(field.SelectionSet, fieldDef?.Type, nextPathDepth, 0, null));
                        }

                        break;
                    }

                case InlineFragmentNode inline:
                    {
                        int nextSpreadDepth = frame.SpreadDepth + 1;
                        if (frame.PathDepth + nextSpreadDepth > maxDepth)
                        {
                            ReportLimitExceeded(context, maxDepth, inline.Location);
                            return;
                        }

                        IGraphQLType? nextType = inline.TypeCondition is not null
                            ? context.Schema.GetType(inline.TypeCondition.Name)
                            : frame.ParentType;
                        if (summaryCache.TryGetValue((inline.SelectionSet, nextType), out SelectionSetSummary childSummary)
                            && ExceedsLimit(childSummary, frame.PathDepth, nextSpreadDepth, maxDepth))
                        {
                            stack.Push(new LocateFrame(inline.SelectionSet, nextType, frame.PathDepth, nextSpreadDepth, null));
                        }

                        break;
                    }

                case FragmentSpreadNode spread:
                    {
                        int nextSpreadDepth = frame.SpreadDepth + 1;
                        int totalDepth = frame.PathDepth + nextSpreadDepth;
                        if (totalDepth > maxDepth)
                        {
                            ReportLimitExceeded(context, maxDepth, spread.Location);
                            return;
                        }

                        if (!context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? target))
                        {
                            break;
                        }

                        IGraphQLType? fragType = context.Schema.GetType(target.TypeCondition.Name);
                        if (summaryCache.TryGetValue((target.SelectionSet, fragType), out SelectionSetSummary childSummary)
                            && ExceedsLimit(childSummary, frame.PathDepth, nextSpreadDepth, maxDepth)
                            && activeFragments.Add(target.Name))
                        {
                            stack.Push(new LocateFrame(target.SelectionSet, fragType, frame.PathDepth, nextSpreadDepth, target.Name));
                        }

                        break;
                    }
            }
        }

        ReportLimitExceeded(context, maxDepth, rootSelectionSet.Location);
    }

    private static int ClampAdd(int a, int b, int cap)
    {
        long sum = (long)a + b;
        return sum >= cap ? cap : (int)sum;
    }

    private static int CountListWrappers(IGraphQLType? type)
    {
        int count = 0;
        while (type is not null)
        {
            switch (type)
            {
                case NonNullType nn:
                    type = nn.InnerType;
                    break;
                case ListType list:
                    count++;
                    type = list.ElementType;
                    break;
                default:
                    return count;
            }
        }

        return count;
    }

    private static void ReportLimitExceeded(ValidationContext context, int maxDepth, SourceLocation location)
    {
        context.ReportError($"Query exceeds maximum expanded selection depth of {maxDepth}.", location);
        context.AbortValidation();
    }
}
