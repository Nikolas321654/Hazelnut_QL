using System.Globalization;
using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;
using LexerType = HazelnutQL.Core.Parsing.Lexer.Lexer;

namespace HazelnutQL.Core.Tests.Properties;

public class LexerPropertyTests
{
    private const string NameAlphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_";

    private static List<Token> Lex(string source) => new LexerType(source).Tokenize();

    private static string ToName(byte[] seed)
    {
        StringBuilder builder = new("n");
        foreach (byte b in seed)
        {
            builder.Append(NameAlphabet[b % NameAlphabet.Length]);
        }

        return builder.ToString();
    }

    [Property(MaxTest = 80)]
    public bool Tokenize_ArbitraryInput_OnlyEverThrowsGraphQLSyntaxException(string? input)
    {
        try
        {
            Lex(input ?? string.Empty);
            return true;
        }
        catch (GraphQLSyntaxException)
        {
            return true;
        }
    }

    [Property(MaxTest = 80)]
    public Property Tokenize_UnicodeAndSurrogateStrings_RoundTripOrThrowSyntaxError(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        string[] unicodeSamples = ["Привіт", "日本語", "\U0001F600", "\U00010000", "\U0010FFFF", "\r\n", "\r", "\n", "abc"];
        StringBuilder sb = new("\"");
        int count = rng.Next(1, 6);
        bool hasHighCodePoint = false;
        for (int i = 0; i < count; i++)
        {
            string s = unicodeSamples[rng.Next(unicodeSamples.Length)];
            if (s is "\U0001F600" or "\U00010000" or "\U0010FFFF" or "Привіт" or "日本語")
            {
                hasHighCodePoint = true;
            }

            sb.Append(s is "\r" or "\n" or "\r\n" ? "\\n" : s);
        }

        sb.Append('"');
        List<Token> tokens = Lex(sb.ToString());
        return (tokens.Count == 2 && tokens[0].TokenKind == TokenKind.String && tokens[1].TokenKind == TokenKind.EndOfFile)
            .ToProperty()
            .Classify(hasHighCodePoint, "above-u00ff");
    }

    [Property]
    public bool Tokenize_ArbitraryInput_WhenSuccessful_EndsWithSingleEofAndHasOrderedInBoundsSpans(string? input)
    {
        string source = input ?? string.Empty;
        List<Token> tokens;
        try
        {
            tokens = Lex(source);
        }
        catch (GraphQLSyntaxException)
        {
            return true;
        }

        bool singleEof = tokens.Count(t => t.TokenKind == TokenKind.EndOfFile) == 1 && tokens[^1].TokenKind == TokenKind.EndOfFile;
        bool spansValid = tokens.All(t => 0 <= t.SourceLocation.Start && t.SourceLocation.Start <= t.SourceLocation.End && t.SourceLocation.End <= source.Length);
        bool ordered = tokens.Zip(tokens.Skip(1), (a, b) => a.SourceLocation.End <= b.SourceLocation.Start).All(x => x);
        bool positive = tokens.All(t => t.SourceLocation.Line >= 1 && t.SourceLocation.Column >= 1);
        return singleEof && spansValid && ordered && positive;
    }

    [Property]
    public bool Tokenize_ArbitraryInput_IsDeterministic(string? input)
    {
        string source = input ?? string.Empty;
        string first = Describe(source);
        string second = Describe(source);
        return first == second;

        static string Describe(string s)
        {
            try
            {
                return string.Join("|", Lex(s).Select(t => $"{t.TokenKind}:{t.Value}:{t.SourceLocation}"));
            }
            catch (GraphQLSyntaxException ex)
            {
                return ex.Message;
            }
        }
    }

    [Property]
    public bool Tokenize_ValidName_RoundTripsAsSingleNameToken(byte[]? seed)
    {
        string name = ToName(seed ?? []);

        List<Token> tokens = Lex(name);

        return tokens.Count == 2 && tokens[0].TokenKind == TokenKind.Name && tokens[0].Value == name;
    }

    [Property]
    public bool Tokenize_Integer_RoundTripsAsIntToken(int value)
    {
        string text = value.ToString(CultureInfo.InvariantCulture);

        List<Token> tokens = Lex(text);

        return tokens.Count == 2 && tokens[0].TokenKind == TokenKind.Int && tokens[0].Value == text;
    }

    [Property]
    public bool Tokenize_FiniteDouble_RoundTripsAsFloatToken(NormalFloat value)
    {
        string text = value.Item.ToString("0.0###############", CultureInfo.InvariantCulture);

        List<Token> tokens = Lex(text);

        return tokens.Count == 2 && tokens[0].TokenKind == TokenKind.Float && tokens[0].Value == text;
    }

    [Property]
    public bool Tokenize_StringWithEveryCharEscapedAsUnicode_DecodesToOriginal(string? original)
    {
        string text = original ?? string.Empty;
        StringBuilder literal = new("\"");
        foreach (char c in text)
        {
            literal.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }

        literal.Append('"');

        if (HasLoneSurrogate(text))
        {
            try
            {
                Lex(literal.ToString());
                return false;
            }
            catch (GraphQLSyntaxException)
            {
                return true;
            }
        }

        List<Token> tokens = Lex(literal.ToString());

        return tokens[0].TokenKind == TokenKind.String && tokens[0].Value == text;

        static bool HasLoneSurrogate(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]))
                {
                    if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                    {
                        return true;
                    }

                    i++;
                }
                else if (char.IsLowSurrogate(s[i]))
                {
                    return true;
                }
            }

            return false;
        }
    }

    [Property]
    public bool Tokenize_ExtraWhitespaceCommasAndComments_DoNotChangeTokenKindsOrValues(byte[]? seedA, byte[]? seedB)
    {
        string a = ToName(seedA ?? []);
        string b = ToName(seedB ?? []);

        List<Token> compact = Lex($"{{{a}:{b}}}");
        List<Token> spaced = Lex($" ,\t{{ # c\n,{a}\r\n,: ,{b}\n}} ,# end");

        return compact.Select(t => (t.TokenKind, t.Value)).SequenceEqual(spaced.Select(t => (t.TokenKind, t.Value)));
    }

    [Property]
    public bool Tokenize_NameTokens_SourceSliceMatchesValue(byte[]? seed)
    {
        string source = $"  # c\n {ToName(seed ?? [])} ";

        Token token = Lex(source)[0];

        return source[token.SourceLocation.Start..token.SourceLocation.End] == token.Value;
    }

    [Property(MaxTest = 60)]
    public Property Tokenize_UnicodeScalarValuesEncodedWithMixedEscapes_RoundTripExactCodePoints(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        int count = rng.Next(1, 25);
        StringBuilder expected = new();
        StringBuilder encoded = new("\"");
        bool hasControlChar = false;
        bool hasAstral = false;

        for (int i = 0; i < count; i++)
        {
            int bucket = rng.Next(5);
            int codePoint = bucket switch
            {
                0 => rng.Next(0x10000, 0x110000),
                1 => rng.Next(0x0000, 0x0020),
                2 => rng.Next(0x0020, 0xD800),
                _ => rng.Next(0xE000, 0x10000)
            };

            if (codePoint < 0x0020)
            {
                hasControlChar = true;
            }
            else if (codePoint >= 0x10000)
            {
                hasAstral = true;
            }

            Rune rune = new(codePoint);
            expected.Append(rune.ToString());

            int mode = rng.Next(4);
            if (mode == 0)
            {
                string hex = codePoint.ToString(rng.Next(2) == 0 ? "X" : "x", CultureInfo.InvariantCulture);
                encoded.Append("\\u{").Append(hex).Append('}');
            }
            else if (mode == 1)
            {
                foreach (char unit in rune.ToString())
                {
                    encoded.Append("\\u").Append(((int)unit).ToString(rng.Next(2) == 0 ? "X4" : "x4", CultureInfo.InvariantCulture));
                }
            }
            else if (mode == 2 && codePoint is '"' or '\\' or '/' or '\b' or '\f' or '\n' or '\r' or '\t')
            {
                encoded.Append(codePoint switch
                {
                    '"' => "\\\"",
                    '\\' => "\\\\",
                    '/' => "\\/",
                    '\b' => "\\b",
                    '\f' => "\\f",
                    '\n' => "\\n",
                    '\r' => "\\r",
                    _ => "\\t"
                });
            }
            else if (codePoint is not ('"' or '\\' or '\n' or '\r'))
            {
                encoded.Append(rune.ToString());
            }
            else
            {
                encoded.Append("\\u{").Append(codePoint.ToString("X", CultureInfo.InvariantCulture)).Append('}');
            }
        }

        encoded.Append('"');
        List<Token> tokens = Lex(encoded.ToString());

        bool ok = tokens.Count == 2
            && tokens[0].TokenKind == TokenKind.String
            && tokens[0].Value == expected.ToString();

        return ok.ToProperty()
            .Classify(hasControlChar, "control-char")
            .Classify(hasAstral, "astral");
    }

    [Property(MaxTest = 60)]
    public Property Tokenize_MixedLineTerminatorsAndComments_TokenLineAndColumnMatchIndependentCounter(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        string[] triviaPool = [" ", "\t", ",", "\n", "\r\n", "\r", "# comment\n", "# cr comment\r", "# crlf\r\n"];
        string[] tokenPool = ["query", "user", "123", "1.5e-2", "\"str\"", "\"\"\"\n  a\r\n  b\r\"\"\"", "{", "}", "..."];

        StringBuilder sourceBuilder = new();
        if (rng.Next(2) == 0)
        {
            sourceBuilder.Append('\uFEFF');
        }

        int tokenCount = rng.Next(3, 15);
        for (int i = 0; i < tokenCount; i++)
        {
            sourceBuilder.Append(triviaPool[rng.Next(triviaPool.Length)]);
            sourceBuilder.Append(tokenPool[rng.Next(tokenPool.Length)]);
            sourceBuilder.Append(triviaPool[rng.Next(triviaPool.Length)]);
        }

        string source = sourceBuilder.ToString();
        List<Token> tokens = Lex(source);

        bool ok = true;
        foreach (Token token in tokens)
        {
            (int expectedLine, int expectedColumn) = ComputeLineAndColumn(source, token.SourceLocation.Start);
            if (token.SourceLocation.Line != expectedLine || token.SourceLocation.Column != expectedColumn)
            {
                ok = false;
                break;
            }
        }

        bool hasLoneCr = source.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\r', StringComparison.Ordinal);
        bool hasBlockString = source.Contains("\"\"\"", StringComparison.Ordinal);
        return ok.ToProperty()
            .Classify(hasLoneCr, "has-lone-cr")
            .Classify(hasBlockString, "has-block-string");

        static (int Line, int Column) ComputeLineAndColumn(string text, int offset)
        {
            int line = 1;
            int column = 1;
            for (int i = 0; i < offset; i++)
            {
                char ch = text[i];
                if (ch == '\n' || (ch == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
                {
                    line++;
                    column = 1;
                }
                else
                {
                    column++;
                }
            }

            return (line, column);
        }
    }
}
