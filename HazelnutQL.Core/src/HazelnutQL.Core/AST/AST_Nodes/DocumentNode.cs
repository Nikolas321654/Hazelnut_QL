using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.AST;

public sealed class DocumentNode : ASTNode
{
    public IReadOnlyList<IDefinitionNode> Definitions { get; init; } = [];
}
