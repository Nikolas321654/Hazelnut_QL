namespace HazelnutQL.Core.Execution.Interfaces;

public interface IResolveFieldContext
{
    object? Source { get; }

    /// <summary>
    /// Gets the coerced arguments for the current field.
    /// Omitted arguments without a schema default value are absent from the dictionary,
    /// whereas arguments explicitly passed as <see langword="null"/> are present with a <see langword="null"/> value.
    /// </summary>
    IReadOnlyDictionary<string, object?> Arguments { get; }

    CancellationToken CancellationToken { get; }
}
