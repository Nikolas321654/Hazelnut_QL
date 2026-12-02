using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.Validation;

public class NoFragmentCyclesRule : IValidationRule
{
    private enum VisitColor
    {
        White,
        Gray,
        Black
    }

    private sealed class DfsFrame(string fragmentName, List<FragmentSpreadNode> spreads)
    {
        public string FragmentName { get; } = fragmentName;
        public List<FragmentSpreadNode> Spreads { get; } = spreads;
        public int NextIndex { get; set; }
    }

    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Fragments.Count == 0)
        {
            return;
        }

        Dictionary<string, VisitColor> colors = new(context.Fragments.Count, StringComparer.Ordinal);
        foreach (string name in context.Fragments.Keys)
        {
            colors[name] = VisitColor.White;
        }

        Stack<DfsFrame> dfsStack = new();

        foreach (FragmentDefinitionNode fragment in context.Fragments.Values)
        {
            if (colors[fragment.Name] != VisitColor.White)
            {
                continue;
            }

            colors[fragment.Name] = VisitColor.Gray;
            dfsStack.Push(new DfsFrame(fragment.Name, CollectSpreadsBounded(fragment.SelectionSet, context.MaxDepth)));

            while (dfsStack.Count > 0)
            {
                DfsFrame frame = dfsStack.Peek();
                if (frame.NextIndex >= frame.Spreads.Count)
                {
                    colors[frame.FragmentName] = VisitColor.Black;
                    dfsStack.Pop();
                    continue;
                }

                FragmentSpreadNode spread = frame.Spreads[frame.NextIndex++];
                if (!context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? target))
                {
                    continue;
                }

                switch (colors[target.Name])
                {
                    case VisitColor.Gray:
                        context.ReportError(
                            $"Cannot spread fragment '{spread.Name}' within itself (fragment cycle detected).",
                            spread.Location);
                        break;

                    case VisitColor.White:
                        colors[target.Name] = VisitColor.Gray;
                        dfsStack.Push(new DfsFrame(target.Name, CollectSpreadsBounded(target.SelectionSet, context.MaxDepth)));
                        break;
                }
            }
        }
    }

    private static List<FragmentSpreadNode> CollectSpreadsBounded(SelectionSetNode rootSelectionSet, int maxDepth)
    {
        List<FragmentSpreadNode> spreads = [];
        Stack<(SelectionSetNode Set, int Depth)> stack = new();
        stack.Push((rootSelectionSet, 0));

        while (stack.Count > 0)
        {
            (SelectionSetNode currentSet, int depth) = stack.Pop();
            if (depth > maxDepth)
            {
                continue;
            }

            IReadOnlyList<ISelectionNode> selections = currentSet.Selections;
            for (int i = selections.Count - 1; i >= 0; i--)
            {
                switch (selections[i])
                {
                    case FieldNode { SelectionSet: not null } field:
                        stack.Push((field.SelectionSet, depth + 1));
                        break;
                    case InlineFragmentNode inline:
                        stack.Push((inline.SelectionSet, depth + 1));
                        break;
                }
            }

            for (int i = 0; i < selections.Count; i++)
            {
                if (selections[i] is FragmentSpreadNode spread)
                {
                    spreads.Add(spread);
                }
            }
        }

        return spreads;
    }
}
