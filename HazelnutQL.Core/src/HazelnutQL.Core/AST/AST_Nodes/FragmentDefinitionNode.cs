using HazelnutQL.Core.AST.Interfaces;

namespace HazelnutQL.Core.AST;

public sealed class FragmentDefinitionNode : ASTNode, IDefinitionNode
{
    public required string Name { get; init; }
    public required NamedTypeNode TypeCondition { get; init; }
    public IReadOnlyList<DirectiveNode> Directives { get; init; } = [];
    public required SelectionSetNode SelectionSet { get; init; }
}
