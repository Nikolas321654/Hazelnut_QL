using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;
using HazelnutQL.Core.Validation.Interfaces;

namespace HazelnutQL.Core.Validation;

public class KnownTypeNamesRule : IValidationRule, IASTVisitor
{
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Walk(this);
    }

    public void EnterOperation(OperationDefinitionNode node, ValidationContext context)
    {
        if (node.Operation == OperationType.Mutation && context.Schema.Mutation is null)
        {
            context.ReportError("Schema is not configured for mutations.", node.Location);
        }
    }

    public void EnterVariableDefinition(VariableDefinitionNode node, ValidationContext context)
    {
        IGraphQLType? type = context.ResolveTypeNode(node.Type);
        IGraphQLType? unwrapped = ValidationContext.Unwrap(type);

        if (unwrapped is null)
        {
            context.ReportError($"Unknown type in variable '${node.Name}'.", node.Location);
        }
        else if (unwrapped is not IInputType)
        {
            context.ReportError($"Variable '${node.Name}' cannot have non-input type '{unwrapped.Name}'.",
                node.Location);
        }
    }

    public void EnterFragmentDefinition(FragmentDefinitionNode node, ValidationContext context)
    {
        IGraphQLType? type = context.Schema.GetType(node.TypeCondition.Name);

        if (type is null)
        {
            context.ReportError($"Unknown type '{node.TypeCondition.Name}' in fragment '{node.Name}'.",
                node.TypeCondition.Location);
        }
        else if (type is not ObjectType and not UnionType)
        {
            context.ReportError($"Fragment '{node.Name}' cannot condition on non-composite type '{type.Name}'.",
                node.TypeCondition.Location);
        }
    }

    public void EnterInlineFragment(InlineFragmentNode node, ValidationContext context)
    {
        IGraphQLType? parentNamed = ValidationContext.Unwrap(context.ParentType);
        
        if (parentNamed is ScalarType)
        {
            context.ReportError($"Fragments cannot be applied to scalar type '{parentNamed.Name}'.", node.Location);
            return;
        }

        if (node.TypeCondition is null)
        {
            return;
        }

        IGraphQLType? conditionType = context.Schema.GetType(node.TypeCondition.Name);
        
        if (conditionType is null)
        {
            context.ReportError($"Unknown type '{node.TypeCondition.Name}' in inline fragment.",
                node.TypeCondition.Location);
            return;
        }

        if (conditionType is not ObjectType and not UnionType)
        {
            context.ReportError($"Inline fragment cannot condition on non-composite type '{conditionType.Name}'.",
                node.TypeCondition.Location);
            return;
        }

        if (parentNamed is not null && !IsTypeCompatible(parentNamed, conditionType))
        {
            context.ReportError(
                $"Fragment cannot be spread here as objects of type '{parentNamed.Name}' can never be of type '{conditionType.Name}'.",
                node.Location);
        }
    }

    public void EnterFragmentSpread(FragmentSpreadNode node, ValidationContext context)
    {
        IGraphQLType? parentNamed = ValidationContext.Unwrap(context.CurrentType);
        
        if (parentNamed is ScalarType)
        {
            context.ReportError($"Fragment '{node.Name}' cannot be applied to scalar type '{parentNamed.Name}'.",
                node.Location);
            return;
        }

        if (!context.Fragments.TryGetValue(node.Name, out var fragment))
        {
            context.ReportError($"Unknown fragment '{node.Name}'.", node.Location);
            return;
        }

        var conditionType = context.Schema.GetType(fragment.TypeCondition.Name);
        
        if (parentNamed is not null && conditionType is not null && !IsTypeCompatible(parentNamed, conditionType))
        {
            context.ReportError(
                $"Fragment '{node.Name}' cannot be spread here as objects of type '{parentNamed.Name}' can never be of type '{conditionType.Name}'.",
                node.Location);
        }
    }

    public void EnterDirective(DirectiveNode node, ValidationContext context)
    {
        if (node.Name is not ("skip" or "include"))
        {
            context.ReportError($"Unknown directive '@{node.Name}'.", node.Location);
            return;
        }

        if (node.Arguments.All(a => a.Name != "if"))
        {
            context.ReportError($"Directive '@{node.Name}' is missing required 'if' argument.", node.Location);
        }
    }

    private static bool IsTypeCompatible(IGraphQLType parentType, IGraphQLType conditionType)
    {
        if (ReferenceEquals(parentType, conditionType))
        {
            return true;
        }

        return (parentType, conditionType) switch
        {
            (UnionType union, ObjectType obj) => union.Contains(obj),
            (ObjectType obj, UnionType union) => union.Contains(obj),
            (UnionType u1, UnionType u2) => u1.PossibleTypes.Any(u2.Contains),
            _ => false
        };
    }
}
