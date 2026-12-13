using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Tests.Validation;

internal static class ValidationTestAssertions
{
    public static void AssertValid(IReadOnlyList<GraphQLError> errors)
    {
        Assert.Empty(errors);
    }

    public static void AssertErrors(
        IReadOnlyList<GraphQLError> errors,
        params (string Message, int Line, int Column)[] expected)
    {
        Assert.Equal(expected.Length, errors.Count);

        for (int i = 0; i < expected.Length; i++)
        {
            GraphQLError actual = errors[i];
            Assert.Equal(expected[i].Message, actual.Message);
            SourceLocation loc = Assert.Single(actual.Locations);
            Assert.Equal((expected[i].Line, expected[i].Column), (loc.Line, loc.Column));
        }
    }
}
