using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.AST.Interfaces;

public interface IDefinitionNode
{
    SourceLocation Location { get; }
}
