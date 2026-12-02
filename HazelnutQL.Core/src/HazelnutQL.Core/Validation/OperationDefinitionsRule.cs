using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.Validation;

public class OperationDefinitionsRule : IValidationRule
{
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<OperationDefinitionNode> operations = [];
        foreach (IDefinitionNode definition in context.Document.Definitions)
        {
            if (definition is OperationDefinitionNode op)
            {
                operations.Add(op);
            }
        }

        if (operations.Count <= 1)
        {
            return;
        }

        HashSet<string> seenNames = new(StringComparer.Ordinal);
        foreach (OperationDefinitionNode op in operations)
        {
            if (string.IsNullOrEmpty(op.Name))
            {
                context.ReportError("This anonymous operation must be the only defined operation.", op.Location);
                continue;
            }

            if (!seenNames.Add(op.Name))
            {
                context.ReportError($"There can be only one operation named '{op.Name}'.", op.Location);
            }
        }
    }
}
