using System.Text.Encodings.Web;
using System.Text.Json;
using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Tests.Execution;

internal sealed record ExpectedError(
    string Message,
    int Line,
    int Column,
    object[]? Path = null);

internal static class ExecutionTestAssertions
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 512
    };

    public static string ToJson(object? value) => JsonSerializer.Serialize(value, JsonOptions);

    public static void AssertSuccess(ExecutionResult result, string expectedDataJson)
    {
        Assert.Empty(result.Errors);
        Assert.False(result.HasErrors);
        Assert.NotNull(result.Data);
        Assert.Equal(expectedDataJson, ToJson(result.Data));
    }

    public static void AssertRequestError(ExecutionResult result, params ExpectedError[] expectedErrors)
    {
        Assert.Null(result.Data);
        AssertErrors(result.Errors, expectedErrors);
    }

    public static void AssertResult(
        ExecutionResult result,
        string? expectedDataJson,
        params ExpectedError[] expectedErrors)
    {
        if (expectedDataJson is null)
        {
            Assert.Null(result.Data);
        }
        else
        {
            Assert.NotNull(result.Data);
            Assert.Equal(expectedDataJson, ToJson(result.Data));
        }

        AssertErrors(result.Errors, expectedErrors);
    }

    private static void AssertErrors(IReadOnlyList<GraphQLError> actualErrors, ExpectedError[] expectedErrors)
    {
        Assert.Equal(expectedErrors.Length, actualErrors.Count);

        for (int i = 0; i < expectedErrors.Length; i++)
        {
            ExpectedError expected = expectedErrors[i];
            GraphQLError actual = actualErrors[i];

            Assert.Equal(expected.Message, actual.Message);
            SourceLocation location = Assert.Single(actual.Locations);
            Assert.Equal((expected.Line, expected.Column), (location.Line, location.Column));

            if (expected.Path is null)
            {
                Assert.Null(actual.Path);
            }
            else
            {
                Assert.NotNull(actual.Path);
                Assert.Equal(expected.Path, actual.Path);
            }
        }
    }
}
