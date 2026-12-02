using System.Text;

namespace HazelnutQL.Core.Parsing.Lexer;

public class Lexer(string? source)
{
    private int _column = 1;
    private int _line = 1;
    private int _position;
    private readonly string _source = source ?? string.Empty;

    public List<Token> Tokenize()
    {
        List<Token> tokens = [];
        Token token;
        do
        {
            token = NextToken();
            tokens.Add(token);
        } while (token.TokenKind != TokenKind.EndOfFile);

        return tokens;
    }

    private bool IsEnd => _position >= _source.Length;

    private char Read()
    {
        if (IsEnd)
        {
            throw new InvalidOperationException("Unexpected end of input.");
        }

        char currentChar = _source[_position++];
        if (currentChar == '\n' || (currentChar == '\r' && PeekAt(0) != '\n'))
        {
            _line++;
            _column = 1;
        }
        else
        {
            _column++;
        }

        return currentChar;
    }

    private int Peek()
    {
        return PeekAt(0);
    }

    private int PeekAt(int offset)
    {
        int index = _position + offset;
        return index >= _source.Length ? -1 : _source[index];
    }

    private GraphQLSyntaxException Error(string message, int line, int column, int? startOffset = null)
    {
        return new GraphQLSyntaxException(message,
            new SourceLocation(line, column, startOffset ?? _position, _position));
    }

    private void SkipIgnored()
    {
        while (!IsEnd)
        {
            int c = Peek();

            if (c is ' ' or '\t' or '\r' or '\n' or ',' or '\uFEFF')
            {
                Read();
                continue;
            }

            if (c == '#')
            {
                Read();
                while (!IsEnd && Peek() is not ('\n' or '\r'))
                {
                    int charLine = _line;
                    int charColumn = _column;
                    int charStart = _position;
                    char ch = Read();

                    if (char.IsSurrogate(ch))
                    {
                        if (char.IsHighSurrogate(ch) && !IsEnd && Peek() is >= 0xDC00 and <= 0xDFFF)
                        {
                            Read();
                            continue;
                        }

                        throw Error("Invalid surrogate character in comment.", charLine, charColumn, charStart);
                    }
                }

                continue;
            }

            break;
        }
    }

    public Token NextToken()
    {
        SkipIgnored();

        int startPosition = _position;
        int startLine = _line;
        int startColumn = _column;

        if (IsEnd)
        {
            return CreateToken(string.Empty, TokenKind.EndOfFile, startLine, startColumn, startPosition);
        }

        char currentChar = (char)Peek();

        (TokenKind Kind, string Value)? punctuator = currentChar switch
        {
            '!' => (TokenKind.Bang, "!"),
            '$' => (TokenKind.Dollar, "$"),
            '&' => (TokenKind.Ampersand, "&"),
            '(' => (TokenKind.ParenL, "("),
            ')' => (TokenKind.ParenR, ")"),
            ':' => (TokenKind.Colon, ":"),
            '=' => (TokenKind.Equals, "="),
            '@' => (TokenKind.At, "@"),
            '[' => (TokenKind.BracketL, "["),
            ']' => (TokenKind.BracketR, "]"),
            '{' => (TokenKind.BraceL, "{"),
            '|' => (TokenKind.Pipe, "|"),
            '}' => (TokenKind.BraceR, "}"),
            _ => null
        };

        if (punctuator is { } p)
        {
            Read();
            return CreateToken(p.Value, p.Kind, startLine, startColumn, startPosition);
        }

        if (currentChar == '.')
        {
            if (PeekAt(1) == '.' && PeekAt(2) == '.')
            {
                Read();
                Read();
                Read();
                return CreateToken("...", TokenKind.Spread, startLine, startColumn, startPosition);
            }

            throw Error("Unexpected '.'. Did you mean '...'?", startLine, startColumn);
        }

        if (currentChar == '"')
        {
            string value = PeekAt(1) == '"' && PeekAt(2) == '"'
                ? ReadBlockString(startLine, startColumn, startPosition)
                : ReadString(startLine, startColumn, startPosition);

            return CreateToken(value, TokenKind.String, startLine, startColumn, startPosition);
        }

        if (IsAsciiDigit(currentChar) || currentChar == '-')
        {
            (string value, TokenKind kind) = ReadNumber(startLine, startColumn);
            return CreateToken(value, kind, startLine, startColumn, startPosition);
        }

        if (IsNameStart(currentChar))
        {
            string value = ReadName();
            TokenKind kind = value switch
            {
                "true" or "false" => TokenKind.Boolean,
                "null" => TokenKind.Null,
                _ => TokenKind.Name
            };

            return CreateToken(value, kind, startLine, startColumn, startPosition);
        }

        if (char.IsSurrogate(currentChar))
        {
            int next = PeekAt(1);
            if (char.IsHighSurrogate(currentChar) && next is >= 0xDC00 and <= 0xDFFF)
            {
                int codePoint = char.ConvertToUtf32(currentChar, (char)next);
                throw Error($"Unexpected character 'U+{codePoint:X4}'.", startLine, startColumn, startPosition);
            }

            throw Error($"Invalid surrogate character U+{(int)currentChar:X4}.", startLine, startColumn, startPosition);
        }

        throw Error($"Unexpected character '{currentChar}'.", startLine, startColumn);
    }

    private static bool IsAsciiDigit(int c)
    {
        return c >= 0 && char.IsAsciiDigit((char)c);
    }

    private static bool IsNameStart(int c)
    {
        return c == '_' || (c >= 0 && char.IsAsciiLetter((char)c));
    }

    private static bool IsNameContinue(int c)
    {
        return c == '_' || (c >= 0 && char.IsAsciiLetterOrDigit((char)c));
    }

    private static int ParseHexDigit(int c)
    {
        return c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'A' and <= 'F' => c - 'A' + 10,
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => -1
        };
    }

    private string ReadName()
    {
        int start = _position;
        while (!IsEnd && IsNameContinue(Peek()))
        {
            Read();
        }

        return _source[start.._position];
    }

    private (string Value, TokenKind Kind) ReadNumber(int startLine, int startColumn)
    {
        int start = _position;
        bool isFloat = false;

        if (Peek() == '-')
        {
            Read();
        }

        if (Peek() == '0')
        {
            Read();
            if (IsAsciiDigit(Peek()))
            {
                throw Error("Invalid number, unexpected digit after 0.", startLine, startColumn, start);
            }
        }
        else
        {
            ReadDigits(startLine, startColumn, start);
        }

        if (Peek() == '.')
        {
            isFloat = true;
            Read();
            ReadDigits(startLine, startColumn, start);
        }

        if (Peek() is 'e' or 'E')
        {
            isFloat = true;
            Read();

            if (Peek() is '+' or '-')
            {
                Read();
            }

            ReadDigits(startLine, startColumn, start);
        }

        if (Peek() == '.' || IsNameStart(Peek()))
        {
            throw Error($"Invalid number, unexpected character '{(char)Peek()}'.", startLine, startColumn, start);
        }

        return (_source[start.._position], isFloat ? TokenKind.Float : TokenKind.Int);
    }

    private void ReadDigits(int startLine, int startColumn, int startPosition)
    {
        if (!IsAsciiDigit(Peek()))
        {
            throw Error("Invalid number, expected a digit.", startLine, startColumn, startPosition);
        }

        while (IsAsciiDigit(Peek()))
        {
            Read();
        }
    }

    private string ReadString(int startLine, int startColumn, int startPosition)
    {
        Read();
        StringBuilder builder = new();

        while (true)
        {
            if (IsEnd)
            {
                throw Error("Unterminated string literal.", startLine, startColumn, startPosition);
            }

            char c = Read();

            if (c == '"')
            {
                return builder.ToString();
            }

            if (c is '\n' or '\r')
            {
                throw Error("Unterminated string literal.", startLine, startColumn, startPosition);
            }

            if (char.IsSurrogate(c))
            {
                AppendValidatedSurrogate(builder, c, _line, _column - 1, _position - 1);
                continue;
            }

            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            int escapeLine = _line;
            int escapeColumn = _column - 1;
            int escapeStart = _position - 1;
            if (IsEnd)
            {
                throw Error("Invalid character escape sequence: '\\'.", escapeLine, escapeColumn, escapeStart);
            }

            char escaped = Read();
            switch (escaped)
            {
                case '"': builder.Append('"'); break;
                case '\\': builder.Append('\\'); break;
                case '/': builder.Append('/'); break;
                case 'b': builder.Append('\b'); break;
                case 'f': builder.Append('\f'); break;
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case 'u': AppendUnicodeEscape(builder, escapeLine, escapeColumn, escapeStart); break;
                default:
                    throw Error($"Invalid character escape sequence: '\\{escaped}'.", escapeLine, escapeColumn,
                        escapeStart);
            }
        }
    }

    private void AppendUnicodeEscape(StringBuilder builder, int line, int column, int escapeStart)
    {
        if (Peek() == '{')
        {
            int braced = ReadBracedCodePoint(line, column, escapeStart);
            builder.Append(new Rune(braced));
            return;
        }

        int code = ReadFourHexDigits(line, column, escapeStart);

        if (code is >= 0xD800 and <= 0xDBFF)
        {
            if (Peek() != '\\' || PeekAt(1) != 'u')
            {
                throw Error("Invalid Unicode escape sequence: lone surrogate.", line, column, escapeStart);
            }

            Read();
            Read();
            int low = ReadFourHexDigits(line, column, escapeStart);
            if (low is < 0xDC00 or > 0xDFFF)
            {
                throw Error("Invalid Unicode escape sequence: invalid surrogate pair.", line, column, escapeStart);
            }

            builder.Append((char)code);
            builder.Append((char)low);
            return;
        }

        if (code is >= 0xDC00 and <= 0xDFFF)
        {
            throw Error("Invalid Unicode escape sequence: lone surrogate.", line, column, escapeStart);
        }

        builder.Append((char)code);
    }

    private int ReadFourHexDigits(int line, int column, int escapeStart)
    {
        int code = 0;
        for (int i = 0; i < 4; i++)
        {
            int digit = ParseHexDigit(Peek());
            if (digit < 0)
            {
                throw Error("Invalid Unicode escape sequence.", line, column, escapeStart);
            }

            code = (code << 4) + digit;
            Read();
        }

        return code;
    }

    private int ReadBracedCodePoint(int line, int column, int escapeStart)
    {
        Read(); // {
        int code = 0;
        int digits = 0;
        while (true)
        {
            int digit = ParseHexDigit(Peek());
            if (digit < 0)
            {
                break;
            }

            Read();
            code = (code << 4) + digit;
            digits++;
            if (code > 0x10FFFF)
            {
                throw Error("Invalid Unicode escape sequence: code point out of range.", line, column, escapeStart);
            }
        }

        if (digits == 0 || Peek() != '}')
        {
            throw Error("Invalid Unicode escape sequence.", line, column, escapeStart);
        }

        Read(); // }
        if (code is >= 0xD800 and <= 0xDFFF)
        {
            throw Error("Invalid Unicode escape sequence: surrogate code point.", line, column, escapeStart);
        }

        return code;
    }

    private string ReadBlockString(int startLine, int startColumn, int startPosition)
    {
        Read();
        Read();
        Read(); // opening """
        StringBuilder raw = new();

        while (true)
        {
            if (IsEnd)
            {
                throw Error("Unterminated block string.", startLine, startColumn, startPosition);
            }

            if (Peek() == '"' && PeekAt(1) == '"' && PeekAt(2) == '"')
            {
                Read();
                Read();
                Read();
                return DedentBlockString(raw.ToString());
            }

            if (Peek() == '\\' && PeekAt(1) == '"' && PeekAt(2) == '"' && PeekAt(3) == '"')
            {
                Read();
                Read();
                Read();
                Read();
                raw.Append("\"\"\"");
                continue;
            }

            char c = Read();
            if (char.IsSurrogate(c))
            {
                AppendValidatedSurrogate(raw, c, _line, _column - 1, _position - 1);
                continue;
            }

            raw.Append(c);
        }
    }

    private void AppendValidatedSurrogate(StringBuilder builder, char c, int line, int column, int startOffset)
    {
        if (char.IsHighSurrogate(c) && !IsEnd && Peek() is >= 0xDC00 and <= 0xDFFF)
        {
            builder.Append(c);
            builder.Append(Read());
            return;
        }

        throw Error("Invalid surrogate character in string.", line, column, startOffset);
    }

    private static string DedentBlockString(string raw)
    {
        List<string> lines = SplitLines(raw);

        int commonIndent = int.MaxValue;
        for (int i = 1; i < lines.Count; i++)
        {
            string line = lines[i];
            int indent = 0;
            while (indent < line.Length && line[indent] is ' ' or '\t')
            {
                indent++;
            }

            if (indent < line.Length && indent < commonIndent)
            {
                commonIndent = indent;
            }
        }

        if (commonIndent != int.MaxValue)
        {
            for (int i = 1; i < lines.Count; i++)
            {
                lines[i] = lines[i].Length >= commonIndent ? lines[i][commonIndent..] : string.Empty;
            }
        }

        int first = 0;
        int last = lines.Count;
        while (first < last && IsBlankLine(lines[first]))
        {
            first++;
        }

        while (last > first && IsBlankLine(lines[last - 1]))
        {
            last--;
        }

        if (first >= last)
        {
            return string.Empty;
        }

        return string.Join('\n', lines.GetRange(first, last - first));
    }

    private static List<string> SplitLines(string raw)
    {
        List<string> lines = [];
        int start = 0;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c is '\r' or '\n')
            {
                lines.Add(raw[start..i]);
                if (c == '\r' && i + 1 < raw.Length && raw[i + 1] == '\n')
                {
                    i++;
                }

                start = i + 1;
            }
        }

        lines.Add(raw[start..]);
        return lines;
    }

    private static bool IsBlankLine(string line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] is not (' ' or '\t'))
            {
                return false;
            }
        }

        return true;
    }

    private Token CreateToken(string value, TokenKind tokenKind, int line, int column, int startPosition)
    {
        return new Token
        {
            Value = value,
            TokenKind = tokenKind,
            SourceLocation = new SourceLocation(line, column, startPosition, _position)
        };
    }
}
