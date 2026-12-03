using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.AST;

public abstract class ASTNode
{
    public SourceLocation Location { get; init; }
}
