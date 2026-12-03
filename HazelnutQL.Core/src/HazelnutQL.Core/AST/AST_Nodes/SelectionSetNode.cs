using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.AST;

public sealed class SelectionSetNode : ASTNode
{
    public IReadOnlyList<ISelectionNode> Selections { get; init; } = [];
}
