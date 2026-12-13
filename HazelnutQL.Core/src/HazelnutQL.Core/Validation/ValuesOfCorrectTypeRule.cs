using HazelnutQL.Core.AST;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;
using HazelnutQL.Core.Validation.Interfaces;

namespace HazelnutQL.Core.Validation;

public class ValuesOfCorrectTypeRule : IValidationRule, IASTVisitor
{
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Walk(this);
    }

    public void EnterVariableDefinition(VariableDefinitionNode node, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);

        if (node.DefaultValue is null)
        {
            return;
        }

        IGraphQLType? varType = context.ResolveTypeNode(node.Type);
        if (varType is not null && Schema.IsInputType(varType))
        {
            ValidateValueLiteral(node.DefaultValue, varType, context, 0);
        }
    }

    public void EnterField(FieldNode node, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);

        FieldDefinition? fieldDef = context.CurrentField;
        if (fieldDef is null)
        {
            return;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (ArgumentNode arg in node.Arguments)
        {
            if (context.ShouldAbortValidation)
            {
                return;
            }

            if (!seen.Add(arg.Name))
            {
                continue;
            }

            if (fieldDef.Arguments.TryGetValue(arg.Name, out ArgumentDefinition? argDef))
            {
                ValidateValueLiteral(arg.Value, argDef.Type, context, 0);
            }
        }
    }

    public void EnterDirective(DirectiveNode node, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(context);

        if (!BuiltInDirectives.IsBuiltIn(node.Name))
        {
            return;
        }

        foreach (ArgumentNode arg in node.Arguments)
        {
            if (arg.Name == BuiltInDirectives.IfArgumentName)
            {
                ValidateValueLiteral(arg.Value, BuiltInDirectives.IfArgumentType, context, 0);
                break;
            }
        }
    }

    private static void ValidateValueLiteral(
        ValueNode valueNode,
        IGraphQLType expectedType,
        ValidationContext context,
        int depth)
    {
        if (context.ShouldAbortValidation)
        {
            return;
        }

        if (depth > context.Limits.MaxValueDepth)
        {
            context.ReportError($"Value exceeds maximum nesting depth of {context.Limits.MaxValueDepth}.", valueNode.Location);
            context.AbortValidation();
            return;
        }

        if (valueNode is VariableNode)
        {
            return;
        }

        if (expectedType is NonNullType nonNull)
        {
            if (valueNode is NullValueNode)
            {
                context.ReportError($"Expected value of type '{expectedType.Name}', found null.", valueNode.Location);
                return;
            }

            ValidateValueLiteral(valueNode, nonNull.InnerType, context, depth);
            return;
        }

        if (valueNode is NullValueNode)
        {
            return;
        }

        if (expectedType is ListType listType)
        {
            if (valueNode is ListValueNode listNode)
            {
                foreach (ValueNode item in listNode.Values)
                {
                    if (context.ShouldAbortValidation)
                    {
                        return;
                    }

                    ValidateValueLiteral(item, listType.ElementType, context, depth + 1);
                }
            }
            else
            {
                ValidateValueLiteral(valueNode, listType.ElementType, context, depth + 1);
            }

            return;
        }

        if (valueNode is ListValueNode)
        {
            context.ReportError($"Expected value of type '{expectedType.Name}', found a list value.", valueNode.Location);
            return;
        }

        if (valueNode is ObjectValueNode objNode)
        {
            HashSet<string> seenFields = new(StringComparer.Ordinal);
            foreach (ObjectFieldNode field in objNode.Fields)
            {
                if (!seenFields.Add(field.Name))
                {
                    context.ReportError($"There can be only one input field named '{field.Name}'.", field.Location);
                }
            }

            context.ReportError($"Expected value of type '{expectedType.Name}', found an object value.", valueNode.Location);
            return;
        }

        if (expectedType is ScalarType scalar)
        {
            try
            {
                scalar.ParseLiteral(valueNode);
            }
            catch (Exception ex) when (!Execution.ExecutionErrorHelper.IsFatal(ex))
            {
                context.ReportError(Execution.ExecutionErrorHelper.NormalizeErrorMessage(ex), valueNode.Location);
            }
        }
    }
}
