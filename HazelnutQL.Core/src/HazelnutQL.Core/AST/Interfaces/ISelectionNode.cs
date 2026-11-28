namespace HazelnutQL.Core.AST.Interfaces;

public interface ISelectionNode
{
    IReadOnlyList<DirectiveNode> Directives { get; }
}
