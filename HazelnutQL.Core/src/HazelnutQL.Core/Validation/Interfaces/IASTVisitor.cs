using HazelnutQL.Core.AST;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Validation.Interfaces;

public interface IASTVisitor
{
    void EnterOperation(OperationDefinitionNode node, ValidationContext context) { }
    void LeaveOperation(OperationDefinitionNode node, ValidationContext context) { }

    void EnterVariableDefinition(VariableDefinitionNode node, ValidationContext context) { }

    void EnterFragmentDefinition(FragmentDefinitionNode node, ValidationContext context) { }
    void LeaveFragmentDefinition(FragmentDefinitionNode node, ValidationContext context) { }

    void EnterField(FieldNode node, ValidationContext context) { }
    void LeaveField(FieldNode node, ValidationContext context) { }

    void EnterArgument(ArgumentNode node, ValidationContext context) { }

    void EnterDirective(DirectiveNode node, ValidationContext context) { }

    void EnterFragmentSpread(FragmentSpreadNode node, ValidationContext context) { }

    void EnterInlineFragment(InlineFragmentNode node, ValidationContext context) { }
    void LeaveInlineFragment(InlineFragmentNode node, ValidationContext context) { }
}
