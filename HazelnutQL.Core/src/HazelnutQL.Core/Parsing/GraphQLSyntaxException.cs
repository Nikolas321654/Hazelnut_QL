using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Parsing;

public sealed class GraphQLSyntaxException(string message, SourceLocation location)
    : Exception($"Syntax Error: {message} ({location.Line}:{location.Column})")
{
    public SourceLocation Location { get; } = location;
}
