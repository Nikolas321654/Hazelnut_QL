using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.Validation;

public class NoUnusedFragmentsRule : IValidationRule
{
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Fragments.Count == 0)
        {
            return;
        }

        HashSet<string> usedFragments = new(StringComparer.Ordinal);
        Stack<SelectionSetNode> stack = new();

        foreach (IDefinitionNode definition in context.Document.Definitions)
        {
            if (definition is OperationDefinitionNode op)
            {
                stack.Push(op.SelectionSet);
            }
        }

        while (stack.Count > 0)
        {
            SelectionSetNode selectionSet = stack.Pop();
            foreach (ISelectionNode selection in selectionSet.Selections)
            {
                switch (selection)
                {
                    case FieldNode { SelectionSet: not null } field:
                        stack.Push(field.SelectionSet);
                        break;

                    case InlineFragmentNode inline:
                        stack.Push(inline.SelectionSet);
                        break;

                    case FragmentSpreadNode spread:
                        if (usedFragments.Add(spread.Name)
                            && context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? frag))
                        {
                            stack.Push(frag.SelectionSet);
                        }

                        break;
                }
            }
        }

        foreach (FragmentDefinitionNode fragment in context.Fragments.Values)
        {
            if (!usedFragments.Contains(fragment.Name))
            {
                context.ReportError($"Fragment '{fragment.Name}' is never used.", fragment.Location);
            }
        }
    }
}
