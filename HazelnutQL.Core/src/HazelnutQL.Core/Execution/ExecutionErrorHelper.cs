namespace HazelnutQL.Core.Execution;

internal static class ExecutionErrorHelper
{
    public static bool IsFatal(Exception ex) =>
        ex is OutOfMemoryException or StackOverflowException;

    public static string NormalizeErrorMessage(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message)
            ? $"Unexpected execution error ({ex.GetType().Name})."
            : ex.Message;
}
