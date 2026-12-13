namespace HazelnutQL.Core.Execution;

/// <summary>
/// Configures resource limits enforced across parsing, validation, variable coercion, and execution.
/// </summary>
public sealed record ExecutionLimits
{
    public const int DefaultMaxTextDepth = 64;
    public const int DefaultMaxTypeDepth = 64;
    public const int DefaultMaxExpandedDepth = 256;
    public const int DefaultMaxValueDepth = 128;
    public const int DefaultMaxValidationWork = 500_000;

    public static ExecutionLimits Default { get; } = new();

    public ExecutionLimits(
        int maxTextDepth = DefaultMaxTextDepth,
        int maxTypeDepth = DefaultMaxTypeDepth,
        int maxExpandedDepth = DefaultMaxExpandedDepth,
        int maxValueDepth = DefaultMaxValueDepth,
        int maxValidationWork = DefaultMaxValidationWork)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTextDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTypeDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExpandedDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxValueDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxValidationWork);

        MaxTextDepth = maxTextDepth;
        MaxTypeDepth = maxTypeDepth;
        MaxExpandedDepth = maxExpandedDepth;
        MaxValueDepth = maxValueDepth;
        MaxValidationWork = maxValidationWork;
    }

    public int MaxTextDepth { get; }

    public int MaxTypeDepth { get; }

    public int MaxExpandedDepth { get; }

    public int MaxValueDepth { get; }

    public int MaxValidationWork { get; }
}
