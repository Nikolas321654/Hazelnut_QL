using HazelnutQL.Core.AST;

namespace HazelnutQL.Core.Validation;

public class NoFragmentCyclesRule : IValidationRule
{
    private enum VisitColor
    {
        White,
        Gray,
        Black
    }

    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Fragments.Count == 0)
        {
            return;
        }

        var colors = new Dictionary<string, VisitColor>(StringComparer.Ordinal);
        foreach (var name in context.Fragments.Keys)
        {
            colors[name] = VisitColor.White;
        }

        foreach (var fragment in context.Fragments.Values)
        {
            if (colors[fragment.Name] == VisitColor.White)
            {
                DetectCycle(fragment, context, colors);
            }
        }
    }

    private static void DetectCycle(
        FragmentDefinitionNode fragment,
        ValidationContext context,
        Dictionary<string, VisitColor> colors)
    {
        colors[fragment.Name] = VisitColor.Gray;

        foreach (var spread in CollectSpreads(fragment.SelectionSet))
        {
            if (!context.Fragments.TryGetValue(spread.Name, out var target))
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
                    DetectCycle(target, context, colors);
                    break;
            }
        }

        colors[fragment.Name] = VisitColor.Black;
    }

    private static IEnumerable<FragmentSpreadNode> CollectSpreads(SelectionSetNode selectionSet)
    {
        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FragmentSpreadNode spread:
                    yield return spread;
                    break;

                case FieldNode { SelectionSet: not null } field:
                    foreach (var nested in CollectSpreads(field.SelectionSet))
                    {
                        yield return nested;
                    }

                    break;

                case InlineFragmentNode inline:
                    foreach (var nested in CollectSpreads(inline.SelectionSet))
                    {
                        yield return nested;
                    }

                    break;
            }
        }
    }
}
