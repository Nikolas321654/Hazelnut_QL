using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;
using LexerType = HazelnutQL.Core.Parsing.Lexer.Lexer;

namespace HazelnutQL.Core.Tests.Parsing.Lexer;

public class LexerStringTests
{
    private static List<Token> Lex(string source) => new LexerType(source).Tokenize();

    private static string LexSingleString(string source)
    {
        List<Token> tokens = Lex(source);
        Assert.Equal(TokenKind.String, tokens[0].TokenKind);
        return tokens[0].Value;
    }

    [Theory]
    [InlineData("\"\"", "")]
    [InlineData("\"hello\"", "hello")]
    [InlineData("\"hello world\"", "hello world")]
    [InlineData("\"tab\there\"", "tab\there")]
    [InlineData("\"h\u00E9llo \u2603 \u043F\u0440\u0438\u0432\u0456\u0442\"", "h\u00E9llo \u2603 \u043F\u0440\u0438\u0432\u0456\u0442")]
    [InlineData("\"\uD83D\uDE00\"", "\uD83D\uDE00")]
    [InlineData("\"{ not: punctuation }\"", "{ not: punctuation }")]
    public void Tokenize_SimpleString_ReturnsContentWithoutQuotes(string source, string expected)
    {
        Assert.Equal(expected, LexSingleString(source));
    }

    [Theory]
    [InlineData("\"\\\"\"", "\"")]
    [InlineData("\"\\\\\"", "\\")]
    [InlineData("\"\\/\"", "/")]
    [InlineData("\"\\b\"", "\b")]
    [InlineData("\"\\f\"", "\f")]
    [InlineData("\"\\n\"", "\n")]
    [InlineData("\"\\r\"", "\r")]
    [InlineData("\"\\t\"", "\t")]
    [InlineData("\"a\\nb\"", "a\nb")]
    public void Tokenize_EscapeSequence_IsDecoded(string source, string expected)
    {
        Assert.Equal(expected, LexSingleString(source));
    }

    [Theory]
    [InlineData("\"\\u0041\"", "A")]
    [InlineData("\"\\u00e9\"", "\u00E9")]
    [InlineData("\"\\u00E9\"", "\u00E9")]
    [InlineData("\"\\u2603\"", "\u2603")]
    [InlineData("\"\\uD83D\\uDE00\"", "\uD83D\uDE00")]
    [InlineData("\"x\\u0041y\"", "xAy")]
    public void Tokenize_UnicodeEscape_IsDecodedWithHexCaseInsensitivity(string source, string expected)
    {
        Assert.Equal(expected, LexSingleString(source));
    }

    [Theory]
    [InlineData("\"\\u12G4\"")]
    [InlineData("\"\\u12\"")]
    [InlineData("\"\\u\"")]
    [InlineData("\"\\uZZZZ\"")]
    public void Tokenize_InvalidUnicodeEscape_Throws(string source)
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex(source));

        Assert.Contains("Invalid Unicode escape sequence", ex.Message);
    }

    [Fact]
    public void Tokenize_InvalidUnicodeEscape_ReportsLocationOfBackslash()
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex("  \"ab\\u12G4\""));

        Assert.Equal(1, ex.Location.Line);
        Assert.Equal(6, ex.Location.Column);
    }

    [Theory]
    [InlineData("\"\\x\"", 'x')]
    [InlineData("\"\\a\"", 'a')]
    [InlineData("\"\\0\"", '0')]
    [InlineData("\"\\ \"", ' ')]
    public void Tokenize_UnknownEscape_ThrowsNamingTheCharacter(string source, char escaped)
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex(source));

        Assert.Contains($"Invalid character escape sequence: '\\{escaped}'", ex.Message);
    }

    [Fact]
    public void Tokenize_UnknownEscape_ReportsLocationOfBackslash()
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex("\"a\\x\""));

        Assert.Equal((1, 3), (ex.Location.Line, ex.Location.Column));
    }

    [Theory]
    [InlineData("\"")]
    [InlineData("\"abc")]
    [InlineData("\"ab\ncd\"")]
    [InlineData("\"ab\rcd\"")]
    [InlineData("\"ab\r\ncd\"")]
    public void Tokenize_UnterminatedString_ThrowsAtOpeningQuote(string source)
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex(source));

        Assert.Equal((1, 1), (ex.Location.Line, ex.Location.Column));
    }

    [Fact]
    public void Tokenize_BackslashAtEndOfInput_ThrowsSyntaxException()
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex("\"abc\\"));

        Assert.Contains("Invalid character escape sequence: '\\'.", ex.Message);
        Assert.Equal((1, 5), (ex.Location.Line, ex.Location.Column));
    }

    [Fact]
    public void Tokenize_UnterminatedString_MessageIsDescriptive()
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex("\"abc"));

        Assert.Contains("Unterminated string literal", ex.Message);
    }

    [Theory]
    [InlineData('\u0001')]
    [InlineData('\u001F')]
    [InlineData('\0')]
    public void Tokenize_ControlCharacterInString_IsAcceptedUnderSept2025(char control)
    {
        List<Token> tokens = Lex($"\"{control}\"");

        Assert.Equal(TokenKind.String, tokens[0].TokenKind);
        Assert.Equal(control.ToString(), tokens[0].Value);
    }

    [Fact]
    public void Tokenize_StringToken_SpansFromOpeningToClosingQuote()
    {
        List<Token> tokens = Lex("  \"ab\" x");

        Assert.Equal(new SourceLocation(1, 3, 2, 6), tokens[0].SourceLocation);
        Assert.Equal((1, 8), (tokens[1].SourceLocation.Line, tokens[1].SourceLocation.Column));
    }

    [Fact]
    public void Tokenize_AdjacentStrings_AreSeparateTokens()
    {
        List<Token> tokens = Lex("\"a\"\"b\"");

        Assert.Equal(["a", "b"], tokens.Take(2).Select(t => t.Value));
    }

    [Fact]
    public void Tokenize_EmptyStringFollowedByQuote_IsNotMistakenForBlockString()
    {
        List<Token> tokens = Lex("\"\" \"x\"");

        Assert.Equal(["", "x"], tokens.Take(2).Select(t => t.Value));
    }

    [Theory]
    [InlineData("\"\"\"hello\"\"\"", "hello")]
    [InlineData("\"\"\"\"\"\"", "")]
    [InlineData("\"\"\"a \"b\" c\"\"\"", "a \"b\" c")]
    [InlineData("\"\"\"a\\nb\"\"\"", "a\\nb")]
    [InlineData("\"\"\"a\\\"\"\"b\"\"\"", "a\"\"\"b")]
    [InlineData("\"\"\"\u00E9 \u2603\"\"\"", "\u00E9 \u2603")]
    public void Tokenize_BlockString_KeepsContentVerbatim(string source, string expected)
    {
        Assert.Equal(expected, LexSingleString(source));
    }

    [Fact]
    public void Tokenize_BlockString_RemovesCommonIndentAndSurroundingBlankLines()
    {
        string value = LexSingleString("\"\"\"\n    Hello\n      World\n    \"\"\"");

        Assert.Equal("Hello\n  World", value);
    }

    [Fact]
    public void Tokenize_BlockString_FirstLineDoesNotContributeToIndent()
    {
        string value = LexSingleString("\"\"\"  first\n    second\"\"\"");

        Assert.Equal("  first\nsecond", value);
    }

    [Fact]
    public void Tokenize_BlockString_PreservesInteriorBlankLines()
    {
        string value = LexSingleString("\"\"\"\n    a\n\n    b\n\"\"\"");

        Assert.Equal("a\n\nb", value);
    }

    [Fact]
    public void Tokenize_BlockString_NormalizesCrLfAndCrToLf()
    {
        Assert.Equal("a\nb", LexSingleString("\"\"\"\r\n  a\r\n  b\r\n\"\"\""));
        Assert.Equal("a\nb", LexSingleString("\"\"\"\r  a\r  b\r\"\"\""));
    }

    [Fact]
    public void Tokenize_BlockString_TabsCountAsIndentation()
    {
        string value = LexSingleString("\"\"\"\n\t\ta\n\t\t\tb\n\"\"\"");

        Assert.Equal("a\n\tb", value);
    }

    [Fact]
    public void Tokenize_BlockString_OnlyBlankLines_ProducesEmptyString()
    {
        Assert.Equal(string.Empty, LexSingleString("\"\"\"\n   \n\t\n\"\"\""));
    }

    [Fact]
    public void Tokenize_BlockString_ShorterWhitespaceLineBecomesEmpty()
    {
        string value = LexSingleString("\"\"\"\n    a\n  \n    b\n\"\"\"");

        Assert.Equal("a\n\nb", value);
    }

    [Fact]
    public void Tokenize_BlockString_ContainingLineBreaks_AdvancesLineNumbersForFollowingTokens()
    {
        List<Token> tokens = Lex("\"\"\"\nline\n\"\"\" next");

        Assert.Equal(TokenKind.String, tokens[0].TokenKind);
        Assert.Equal((1, 1), (tokens[0].SourceLocation.Line, tokens[0].SourceLocation.Column));
        Assert.Equal("next", tokens[1].Value);
        Assert.Equal((3, 5), (tokens[1].SourceLocation.Line, tokens[1].SourceLocation.Column));
    }

    [Theory]
    [InlineData("\"\"\"abc")]
    [InlineData("\"\"\"abc\"\"")]
    [InlineData("\"\"\"")]
    [InlineData("\"\"\"abc\\\"\"\"")]
    public void Tokenize_UnterminatedBlockString_ThrowsAtOpeningQuotes(string source)
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex(source));

        Assert.Contains("Unterminated block string", ex.Message);
        Assert.Equal((1, 1), (ex.Location.Line, ex.Location.Column));
    }

    [Fact]
    public void Tokenize_BlockStringAllowsControlCharactersAndNewlines()
    {
        string value = LexSingleString("\"\"\"a\u0001b\"\"\"");

        Assert.Equal("a\u0001b", value);
    }

    [Theory]
    [InlineData("\"\\u{0}\"", "\0")]
    [InlineData("\"\\u{41}\"", "A")]
    [InlineData("\"\\u{00000041}\"", "A")]
    [InlineData("\"\\u{00e9}\"", "\u00E9")]
    [InlineData("\"\\u{00E9}\"", "\u00E9")]
    [InlineData("\"\\u{D7FF}\"", "\uD7FF")]
    [InlineData("\"\\u{E000}\"", "\uE000")]
    [InlineData("\"\\u{10000}\"", "\U00010000")]
    [InlineData("\"\\u{1F600}\"", "\uD83D\uDE00")]
    [InlineData("\"\\u{10FFFF}\"", "\U0010FFFF")]
    [InlineData("\"\\u{10ffff}\"", "\U0010FFFF")]
    public void Tokenize_BracedUnicodeEscape_DecodesBmpAndAstralCodePoints(string source, string expected)
    {
        Assert.Equal(expected, LexSingleString(source));
    }

    [Theory]
    [InlineData("\"\\u{}\"", "Invalid Unicode escape sequence.", 1, 2, 1)]
    [InlineData("\"\\u{1234\"", "Invalid Unicode escape sequence.", 1, 2, 1)]
    [InlineData("\"\\u{\"", "Invalid Unicode escape sequence.", 1, 2, 1)]
    [InlineData("\"\\u{12G4}\"", "Invalid Unicode escape sequence.", 1, 2, 1)]
    [InlineData("\"\\u{110000}\"", "Invalid Unicode escape sequence: code point out of range.", 1, 2, 1)]
    [InlineData("\"\\u{FFFFFF}\"", "Invalid Unicode escape sequence: code point out of range.", 1, 2, 1)]
    [InlineData("\"\\u{D800}\"", "Invalid Unicode escape sequence: surrogate code point.", 1, 2, 1)]
    [InlineData("\"\\u{DBFF}\"", "Invalid Unicode escape sequence: surrogate code point.", 1, 2, 1)]
    [InlineData("\"\\u{DC00}\"", "Invalid Unicode escape sequence: surrogate code point.", 1, 2, 1)]
    [InlineData("\"\\u{DFFF}\"", "Invalid Unicode escape sequence: surrogate code point.", 1, 2, 1)]
    public void Tokenize_InvalidBracedUnicodeEscape_ThrowsWithMessageAndLocation(
        string source,
        string expectedMessage,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex(source));

        Assert.Contains(expectedMessage, ex.Message);
        Assert.Equal(expectedLine, ex.Location.Line);
        Assert.Equal(expectedColumn, ex.Location.Column);
        Assert.Equal(expectedStart, ex.Location.Start);
    }

    [Theory]
    [InlineData("\"\\uD7FF\"", "\uD7FF")]
    [InlineData("\"\\uE000\"", "\uE000")]
    [InlineData("\"\\uD800\\uDC00\"", "\uD800\uDC00")]
    [InlineData("\"\\uDBFF\\uDFFF\"", "\uDBFF\uDFFF")]
    public void Tokenize_SurrogateBoundariesAndPairs_DecodeCorrectly(string source, string expected)
    {
        Assert.Equal(expected, LexSingleString(source));
    }

    [Theory]
    [InlineData("\"\\uD800\"", "Invalid Unicode escape sequence: lone surrogate.")]
    [InlineData("\"\\uD800a\"", "Invalid Unicode escape sequence: lone surrogate.")]
    [InlineData("\"\\uD800\\n\"", "Invalid Unicode escape sequence: lone surrogate.")]
    [InlineData("\"\\uDC00\"", "Invalid Unicode escape sequence: lone surrogate.")]
    [InlineData("\"\\uDFFF\"", "Invalid Unicode escape sequence: lone surrogate.")]
    [InlineData("\"\\uD800\\uDBFF\"", "Invalid Unicode escape sequence: invalid surrogate pair.")]
    [InlineData("\"\\uD800\\uE000\"", "Invalid Unicode escape sequence: invalid surrogate pair.")]
    [InlineData("\"\\uD800\\u0041\"", "Invalid Unicode escape sequence: invalid surrogate pair.")]
    public void Tokenize_InvalidSurrogateEscape_ThrowsWithMessageAndLocation(string source, string expectedMessage)
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex(source));

        Assert.Contains(expectedMessage, ex.Message);
        Assert.Equal((1, 2, 1), (ex.Location.Line, ex.Location.Column, ex.Location.Start));
    }

    [Fact]
    public void Tokenize_RawSurrogatePairInBlockString_IsAccepted()
    {
        Assert.Equal("\uD83D\uDE00", LexSingleString("\"\"\"\uD83D\uDE00\"\"\""));
    }

    [Theory]
    [InlineData("\"", 0xD800, "b\"", 1, 3, 2)]
    [InlineData("\"", 0xD800, "\"", 1, 3, 2)]
    [InlineData("\"", 0xDC00, "b\"", 1, 3, 2)]
    [InlineData("\"\"\"", 0xD800, "b\"\"\"", 1, 5, 4)]
    [InlineData("\"\"\"", 0xDC00, "b\"\"\"", 1, 5, 4)]
    public void Tokenize_RawLoneSurrogateInStringOrBlockString_ThrowsSyntaxException(
        string prefix,
        int surrogateCodeUnit,
        string suffix,
        int expectedLine,
        int expectedColumn,
        int expectedStart)
    {
        string source = $"{prefix}a{(char)surrogateCodeUnit}{suffix}";
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex(source));

        Assert.Contains("Invalid surrogate character in string.", ex.Message);
        Assert.Equal((expectedLine, expectedColumn, expectedStart), (ex.Location.Line, ex.Location.Column, ex.Location.Start));
    }

    [Fact]
    public void Tokenize_BlockStringEscapedTripleQuoteBeforeClosingDelimiter_IncludesTripleQuote()
    {
        Assert.Equal("a\"\"\"", LexSingleString("\"\"\"a\\\"\"\"\"\"\""));
    }

    [Fact]
    public void Tokenize_StringWithUnescapedNewline_ReportsUnterminatedMessageAndOpeningStart()
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Lex("  \"abc\ndef\""));

        Assert.Contains("Unterminated string literal.", ex.Message);
        Assert.Equal((1, 3, 2), (ex.Location.Line, ex.Location.Column, ex.Location.Start));
    }
}
