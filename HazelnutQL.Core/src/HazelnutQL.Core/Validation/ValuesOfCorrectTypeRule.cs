using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;
using HazelnutQL.Core.Validation.Interfaces;

namespace HazelnutQL.Core.Validation;

public class ValuesOfCorrectTypeRule : IValidationRule, IASTVisitor
{
    private static readonly NonNullType NonNullBoolean = new(ScalarTypes.Boolean);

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
        if (varType is not null && Schema.Schema.IsInputType(varType))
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

        if (node.Name is not ("skip" or "include"))
        {
            return;
        }

        foreach (ArgumentNode arg in node.Arguments)
        {
            if (arg.Name == "if")
            {
                ValidateValueLiteral(arg.Value, NonNullBoolean, context, 0);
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
        if (depth > context.MaxDepth)
        {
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
            catch (FormatException ex)
            {
                context.ReportError(ex.Message, valueNode.Location);
            }
        }
    }
}
