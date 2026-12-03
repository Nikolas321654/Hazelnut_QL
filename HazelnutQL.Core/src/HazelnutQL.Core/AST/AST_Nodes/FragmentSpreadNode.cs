using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.AST;

public sealed class FragmentSpreadNode : ASTNode, ISelectionNode
{
    public required string Name { get; init; }
    public IReadOnlyList<DirectiveNode> Directives { get; init; } = [];
}
