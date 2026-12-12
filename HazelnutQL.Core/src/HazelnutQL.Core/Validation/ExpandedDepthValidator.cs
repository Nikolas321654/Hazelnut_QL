using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing.Lexer;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Validation;

internal static class ExpandedDepthValidator
{
    private sealed class TraversalFrame(
        SelectionSetNode selectionSet,
        IGraphQLType? parentType,
        int pathDepth,
        int spreadDepth,
        string? fragmentName,
        int startDepth)
    {
        public SelectionSetNode SelectionSet { get; } = selectionSet;
        public IGraphQLType? ParentType { get; } = parentType;
        public int PathDepth { get; } = pathDepth;
        public int SpreadDepth { get; } = spreadDepth;
        public int TotalDepth => PathDepth + SpreadDepth;
        public string? FragmentName { get; } = fragmentName;
        public int StartDepth { get; } = startDepth;
        public int NextIndex { get; set; }
    }

    public static bool Validate(ValidationContext context)
    {
        int maxDepth = context.Limits.MaxExpandedDepth;
        Dictionary<string, int> maxPassedStartDepth = new(StringComparer.Ordinal);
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
                        if (!CheckSelectionSet(op.SelectionSet, rootType, maxDepth, context, maxPassedStartDepth, activeFragments))
                        {
                            return false;
                        }

                        break;
                    }

                case FragmentDefinitionNode frag:
                    {
                        if (maxPassedStartDepth.ContainsKey(frag.Name))
                        {
                            continue;
                        }

                        IGraphQLType? fragType = context.Schema.GetType(frag.TypeCondition.Name);
                        activeFragments.Add(frag.Name);
                        bool ok = CheckSelectionSet(frag.SelectionSet, fragType, maxDepth, context, maxPassedStartDepth, activeFragments, frag.Name);
                        activeFragments.Remove(frag.Name);
                        if (!ok)
                        {
                            return false;
                        }

                        break;
                    }
            }
        }

        return true;
    }

    private static bool CheckSelectionSet(
        SelectionSetNode rootSelectionSet,
        IGraphQLType? rootParentType,
        int maxDepth,
        ValidationContext context,
        Dictionary<string, int> maxPassedStartDepth,
        HashSet<string> activeFragments,
        string? rootFragmentName = null)
    {
        Stack<TraversalFrame> stack = new();
        stack.Push(new TraversalFrame(rootSelectionSet, rootParentType, 0, 0, rootFragmentName, 0));

        while (stack.Count > 0)
        {
            TraversalFrame frame = stack.Peek();
            IReadOnlyList<ISelectionNode> selections = frame.SelectionSet.Selections;

            if (frame.NextIndex >= selections.Count)
            {
                stack.Pop();
                if (frame.FragmentName is not null)
                {
                    activeFragments.Remove(frame.FragmentName);
                    int prev = maxPassedStartDepth.GetValueOrDefault(frame.FragmentName, -1);
                    if (frame.StartDepth > prev)
                    {
                        maxPassedStartDepth[frame.FragmentName] = frame.StartDepth;
                    }
                }

                continue;
            }

            ISelectionNode selection = selections[frame.NextIndex++];
            IGraphQLType? parentNamed = ValidationContext.Unwrap(frame.ParentType);

            switch (selection)
            {
                case FieldNode field:
                    {
                        FieldDefinition? fieldDef = null;
                        if (parentNamed is ObjectType obj)
                        {
                            obj.Fields.TryGetValue(field.Name, out fieldDef);
                        }

                        int nextPathDepth = frame.PathDepth + 1 + CountListWrappers(fieldDef?.Type);
                        if (field.SelectionSet is not null)
                        {
                            if (nextPathDepth > maxDepth)
                            {
                                ReportLimitExceeded(context, maxDepth, field.SelectionSet.Location);
                                return false;
                            }

                            stack.Push(new TraversalFrame(field.SelectionSet, fieldDef?.Type, nextPathDepth, 0, null, 0));
                        }

                        break;
                    }

                case InlineFragmentNode inline:
                    {
                        int nextSpreadDepth = frame.SpreadDepth + 1;
                        if (frame.PathDepth + nextSpreadDepth > maxDepth)
                        {
                            ReportLimitExceeded(context, maxDepth, inline.Location);
                            return false;
                        }

                        IGraphQLType? nextType = inline.TypeCondition is not null
                            ? context.Schema.GetType(inline.TypeCondition.Name)
                            : frame.ParentType;
                        stack.Push(new TraversalFrame(inline.SelectionSet, nextType, frame.PathDepth, nextSpreadDepth, null, 0));
                        break;
                    }

                case FragmentSpreadNode spread:
                    {
                        int nextSpreadDepth = frame.SpreadDepth + 1;
                        int totalDepth = frame.PathDepth + nextSpreadDepth;
                        if (totalDepth > maxDepth)
                        {
                            ReportLimitExceeded(context, maxDepth, spread.Location);
                            return false;
                        }

                        if (!context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? target))
                        {
                            continue;
                        }

                        if (maxPassedStartDepth.TryGetValue(target.Name, out int passedDepth) && totalDepth <= passedDepth)
                        {
                            continue;
                        }

                        if (!activeFragments.Add(target.Name))
                        {
                            continue;
                        }

                        IGraphQLType? fragType = context.Schema.GetType(target.TypeCondition.Name);
                        stack.Push(new TraversalFrame(target.SelectionSet, fragType, frame.PathDepth, nextSpreadDepth, target.Name, totalDepth));
                        break;
                    }
            }
        }

        return true;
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
