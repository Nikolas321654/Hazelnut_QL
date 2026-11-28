using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.AST;

public sealed class InlineFragmentNode : ASTNode, ISelectionNode
{
    public NamedTypeNode? TypeCondition { get; init; }
    public IReadOnlyList<DirectiveNode> Directives { get; init; } = [];
    public required SelectionSetNode SelectionSet { get; init; }
}
