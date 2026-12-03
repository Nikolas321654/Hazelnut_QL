namespace HazelnutQL.Core.Execution;

public class ExecutionResult
{
    public IReadOnlyDictionary<string, object?>? Data { get; init; }

    public IReadOnlyList<GraphQLError> Errors { get; init; } = [];

    public bool HasErrors => Errors.Count > 0;
}
