using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Execution;

internal sealed class GraphQLRequestException : Exception
{
    public GraphQLRequestException(string message, SourceLocation? location = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Location = location;
    }

    public SourceLocation? Location { get; }
}
