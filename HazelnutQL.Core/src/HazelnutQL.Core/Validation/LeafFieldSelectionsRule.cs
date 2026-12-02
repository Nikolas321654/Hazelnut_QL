using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Validation.Interfaces;

namespace HazelnutQL.Core.Validation;

public class LeafFieldSelectionsRule : IValidationRule, IASTVisitor
{
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Walk(this);
    }

    public void EnterField(FieldNode node, ValidationContext context)
    {
        var parentNamed = ValidationContext.Unwrap(context.ParentType);
        if (parentNamed is null)
        {
            return;
        }

        if (parentNamed is UnionType)
        {
            context.ReportError(
                $"Cannot query field '{node.Name}' on union type '{parentNamed.Name}'. Use an inline or named fragment.",
                node.Location);
            return;
        }

        if (parentNamed is not ObjectType obj)
        {
            return;
        }

        if (!obj.Fields.TryGetValue(node.Name, out var fieldDef))
        {
            context.ReportError($"Cannot query field '{node.Name}' on type '{obj.Name}'.", node.Location);
            return;
        }

        ValidateArguments(node, fieldDef, context);

        var fieldNamed = ValidationContext.Unwrap(fieldDef.Type);
        switch (fieldNamed)
        {
            case ScalarType when node.SelectionSet is not null:
                context.ReportError(
                    $"Field '{node.Name}' must not have a selection since type '{fieldNamed.Name}' has no subfields.",
                    node.SelectionSet.Location);
                break;

            case ObjectType or UnionType when node.SelectionSet is null:
                context.ReportError(
                    $"Field '{node.Name}' of type '{fieldNamed.Name}' must have a selection of subfields.",
                    node.Location);
                break;
        }
    }

    private static void ValidateArguments(FieldNode node, FieldDefinition fieldDef, ValidationContext context)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var arg in node.Arguments)
        {
            if (!seen.Add(arg.Name))
            {
                context.ReportError($"Duplicate argument '{arg.Name}' on field '{node.Name}'.", arg.Location);
                continue;
            }

            if (!fieldDef.Arguments.ContainsKey(arg.Name))
            {
                context.ReportError($"Unknown argument '{arg.Name}' on field '{node.Name}'.", arg.Location);
            }
        }

        foreach (var requiredArg in fieldDef.Arguments.Values)
        {
            if (requiredArg.Type is NonNullType && !requiredArg.HasDefaultValue && !seen.Contains(requiredArg.Name))
            {
                context.ReportError(
                    $"Field '{node.Name}' argument '{requiredArg.Name}' of type '{requiredArg.Type.Name}' is required, but it was not provided.",
                    node.Location);
            }
        }
    }
}
