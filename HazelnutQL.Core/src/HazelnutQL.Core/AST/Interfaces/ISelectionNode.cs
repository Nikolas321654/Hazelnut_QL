using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.AST.Interfaces;

public interface ISelectionNode
{
    SourceLocation Location { get; }

    IReadOnlyList<DirectiveNode> Directives { get; }
}
