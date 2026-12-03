using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Execution;

public sealed class GraphQLError
{
    public GraphQLError(
        string message,
        IReadOnlyList<SourceLocation>? locations = null,
        IReadOnlyList<object>? path = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Message = message;
        Locations = locations ?? [];
        Path = path;
    }

    public string Message { get; }

    public IReadOnlyList<SourceLocation> Locations { get; }

    public IReadOnlyList<object>? Path { get; }

    public override string ToString() => Message;
}
