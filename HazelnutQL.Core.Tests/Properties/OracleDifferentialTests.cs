using System.Globalization;
using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;
using HC = HotChocolate.Language;
using LexerType = HazelnutQL.Core.Parsing.Lexer.Lexer;

namespace HazelnutQL.Core.Tests.Properties;

public class OracleDifferentialTests
{
    private static readonly string[] FieldNames = ["id", "name", "age", "score", "items", "node", "query", "on"];
    private static readonly string[] AliasNames = ["a1", "b2", "customName", "renamed"];
    private static readonly string[] TypeNames = ["Int", "Float", "String", "Boolean", "ID", "User", "Item"];
    private static readonly string[] EnumNames = ["ACTIVE", "PENDING", "FAST"];
    private static readonly string[] TriviaPool = [" ", "\t", ",", "\n", "\r\n", "\r", " # c\n", " , # r\r"];
    private static readonly string[] PerturbationTokens =
    [
        "{", "}", "(", ")", "[", "]", ":", "=", "$", "@", "!", "...",
        "name", "on", "query", "mutation", "fragment", "true", "false", "null",
        "123", "1.5", "\"s\"", "1a", "\"unterminated", "\\", "."
    ];

    [Property(MaxTest = 120)]
    public Property Tokenize_GeneratedTokenSequencesWithMixedTriviaAndLineEndings_MatchesReferenceReaderTokensAndPositions(
        DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        string[] tokenSamples =
        [
            "!", "$", "&", "(", ")", "...", ":", "=", "@", "[", "]", "{", "|", "}",
            "query", "mutation", "fragment", "on", "user_1", "true", "false", "null",
            "0", "-42", "1.5e-3", "-0.25", "\"hello\\nworld\"", "\"\"\"\n  a\r\n  b\n\"\"\""
        ];

        StringBuilder sb = new();
        int count = rng.Next(2, 20);
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                AppendSep(sb, rng, injectTrivia: true);
            }

            sb.Append(tokenSamples[rng.Next(tokenSamples.Length)]);
        }

        string source = sb.ToString();
        List<Token> hazelnutTokens = new LexerType(source).Tokenize();

        List<(TokenKind Kind, string Value, int Line, int Column)> refTokens = [];
        HC.Utf8GraphQLReader reader = new(Encoding.UTF8.GetBytes(source));
        while (reader.Read())
        {
            if (reader.Kind == HC.TokenKind.Comment)
            {
                continue;
            }

            (TokenKind mappedKind, string mappedValue) = MapRefToken(reader);
            refTokens.Add((mappedKind, mappedValue, reader.Line, reader.Column));
        }

        refTokens.Add((TokenKind.EndOfFile, string.Empty, reader.Line, reader.Column));

        string diff = string.Empty;
        bool match = hazelnutTokens.Count == refTokens.Count;
        bool prevWasMultilineBlockString = false;
        int brokenColumnLine = -1;
        if (!match)
        {
            diff = $"count actual={hazelnutTokens.Count}, ref={refTokens.Count}";
        }
        else
        {
            for (int i = 0; i < hazelnutTokens.Count; i++)
            {
                Token actual = hazelnutTokens[i];
                (TokenKind Kind, string Value, int Line, int Column) expected = refTokens[i];

                if (prevWasMultilineBlockString)
                {
                    brokenColumnLine = actual.SourceLocation.Line;
                    prevWasMultilineBlockString = false;
                }
                else if (actual.SourceLocation.Line != brokenColumnLine)
                {
                    brokenColumnLine = -1;
                }

                bool skipColumn = expected.Kind == TokenKind.EndOfFile
                    || actual.SourceLocation.Line == brokenColumnLine;
                bool positionMatches = skipColumn
                    ? actual.SourceLocation.Line == expected.Line
                    : actual.SourceLocation.Line == expected.Line && actual.SourceLocation.Column == expected.Column;

                if (actual.TokenKind != expected.Kind
                    || actual.Value != expected.Value
                    || !positionMatches)
                {
                    match = false;
                    diff = $"idx={i}: actual=({actual.TokenKind},{actual.Value},{actual.SourceLocation.Line},{actual.SourceLocation.Column}) vs ref=({expected.Kind},{expected.Value},{expected.Line},{expected.Column})";
                    break;
                }

                prevWasMultilineBlockString = actual.TokenKind == TokenKind.String
                    && actual.Value.Contains('\n', StringComparison.Ordinal);
            }
        }

        return match.ToProperty()
            .Label($"Token mismatch ({diff}) on source: {source}")
            .Classify(source.Contains("\"\"\"", StringComparison.Ordinal), "has-block-string")
            .Classify(source.Contains('\r'), "has-cr");
    }

    private static (TokenKind Kind, string Value) MapRefToken(HC.Utf8GraphQLReader reader)
    {
        return reader.Kind switch
        {
            HC.TokenKind.Bang => (TokenKind.Bang, "!"),
            HC.TokenKind.Dollar => (TokenKind.Dollar, "$"),
            HC.TokenKind.Ampersand => (TokenKind.Ampersand, "&"),
            HC.TokenKind.LeftParenthesis => (TokenKind.ParenL, "("),
            HC.TokenKind.RightParenthesis => (TokenKind.ParenR, ")"),
            HC.TokenKind.Spread => (TokenKind.Spread, "..."),
            HC.TokenKind.Colon => (TokenKind.Colon, ":"),
            HC.TokenKind.Equal => (TokenKind.Equals, "="),
            HC.TokenKind.At => (TokenKind.At, "@"),
            HC.TokenKind.LeftBracket => (TokenKind.BracketL, "["),
            HC.TokenKind.RightBracket => (TokenKind.BracketR, "]"),
            HC.TokenKind.LeftBrace => (TokenKind.BraceL, "{"),
            HC.TokenKind.Pipe => (TokenKind.Pipe, "|"),
            HC.TokenKind.RightBrace => (TokenKind.BraceR, "}"),
            HC.TokenKind.Integer => (TokenKind.Int, Encoding.UTF8.GetString(reader.Value)),
            HC.TokenKind.Float => (TokenKind.Float, Encoding.UTF8.GetString(reader.Value)),
            HC.TokenKind.String or HC.TokenKind.BlockString => (TokenKind.String, reader.GetString()),
            HC.TokenKind.Name => Encoding.UTF8.GetString(reader.Value) switch
            {
                "true" => (TokenKind.Boolean, "true"),
                "false" => (TokenKind.Boolean, "false"),
                "null" => (TokenKind.Null, "null"),
                string name => (TokenKind.Name, name)
            },
            _ => throw new InvalidOperationException($"Unexpected token kind: {reader.Kind}")
        };
    }

    [Property(MaxTest = 120)]
    public Property Parse_GeneratedInScopeDocuments_MatchesReferenceParserAcceptAndNormalizedAst(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        string source = GenerateDocumentText(rng, injectTrivia: rng.Next(2) == 0);

        DocumentNode hazelnutAst = Parser.Parse(source);
        HC.DocumentNode referenceAst = HC.Utf8GraphQLParser.Parse(source);

        string hazelnutCanonical = CanonicalizeHazelnut(hazelnutAst);
        string referenceCanonical = CanonicalizeReference(referenceAst);

        return (hazelnutCanonical == referenceCanonical)
            .ToProperty()
            .Classify(source.Contains("...", StringComparison.Ordinal), "has-fragments")
            .Classify(source.Contains('@'), "has-directives");
    }

    [Property(MaxTest = 500)]
    public Property Parse_RandomlyPerturbedDocuments_AgreesOnAcceptRejectAndAstWithReferenceParser(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        string baseDoc = GenerateDocumentText(rng, injectTrivia: false);
        string mutated = PerturbDocument(baseDoc, rng);

        // HotChocolate's parser leniently accepts empty `()` and empty `{}`, whereas the GraphQL spec requires >= 1 item.
        if (System.Text.RegularExpressions.Regex.IsMatch(mutated, @"\([\s,]*\)|\{[\s,]*\}"))
        {
            return true.ToProperty().Classify(true, "empty-delimiter-skipped");
        }

        bool hazelnutAccepted;
        string? hazelnutCanonical = null;
        try
        {
            DocumentNode doc = Parser.Parse(mutated);
            hazelnutAccepted = true;
            hazelnutCanonical = CanonicalizeHazelnut(doc);
        }
        catch (GraphQLSyntaxException)
        {
            hazelnutAccepted = false;
        }

        bool referenceAccepted;
        string? referenceCanonical = null;
        try
        {
            HC.DocumentNode refDoc = HC.Utf8GraphQLParser.Parse(mutated);
            if (!IsWithinHazelnutScope(refDoc) || (!hazelnutAccepted && ContainsUnsupportedDescription(mutated)))
            {
                return true.ToProperty().Classify(true, "out-of-scope-skipped");
            }

            referenceAccepted = true;
            referenceCanonical = CanonicalizeReference(refDoc);
        }
        catch (Exception ex) when (ex is HC.SyntaxException or IndexOutOfRangeException)
        {
            referenceAccepted = false;
        }

        if (hazelnutAccepted != referenceAccepted)
        {
            return false.ToProperty().Label($"hazelnut={hazelnutAccepted}, ref={referenceAccepted}, input={mutated}");
        }

        bool astMatch = !hazelnutAccepted || hazelnutCanonical == referenceCanonical;
        return astMatch.ToProperty()
            .Label($"AST mismatch on input={mutated}\nhazelnut={hazelnutCanonical}\nref={referenceCanonical}")
            .Classify(hazelnutAccepted, "both-accepted")
            .Classify(!hazelnutAccepted, "both-rejected");
    }

    [Theory]
    [InlineData("query Q($limit: Int = 10 @deprecated) { users }")]
    [InlineData("{ a(s: \"\"\"a\\\"\"\"\"\"\") }")]
    [InlineData("query query($mutation: Int = 1 @on(fragment: true)) { true: false(null: on) }")]
    [InlineData("{ a(s: \"\\uD83D\\uDE00\") }")]
    [InlineData("fragment F on User { ... on User { id } ... { name } } query { ...F }")]
    [InlineData("{ a(arg: [1, ]) }")]
    public void Parse_SpecEdgeCases_MatchReferenceParserCanonicalAst(string source)
    {
        DocumentNode hazelnutAst = Parser.Parse(source);
        HC.DocumentNode referenceAst = HC.Utf8GraphQLParser.Parse(source);

        Assert.Equal(CanonicalizeReference(referenceAst), CanonicalizeHazelnut(hazelnutAst));
    }

    [Theory]
    [InlineData("fragment on on User { id }")]
    [InlineData("query Q($x: Int = [$v]) { a }")]
    [InlineData("{ a(x:) }")]
    [InlineData("{ ... on { id } }")]
    public void Parse_InvalidInputs_AreRejectedByBothParsers(string source)
    {
        Assert.Throws<GraphQLSyntaxException>(() => Parser.Parse(source));
        Assert.Throws<HC.SyntaxException>(() => HC.Utf8GraphQLParser.Parse(source));
    }

    private static bool IsWithinHazelnutScope(HC.DocumentNode doc)
    {
        if (doc.Definitions.Count == 0)
        {
            return false;
        }

        foreach (HC.IDefinitionNode def in doc.Definitions)
        {
            switch (def)
            {
                case HC.OperationDefinitionNode op:
                    if (op.Operation == HC.OperationType.Subscription)
                    {
                        return false;
                    }

                    break;

                case HC.FragmentDefinitionNode:
                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    private static bool ContainsUnsupportedDescription(string source)
    {
        try
        {
            List<Token> tokens = new LexerType(source).Tokenize();
            int braceDepth = 0;
            int parenDepth = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                Token token = tokens[i];
                switch (token.TokenKind)
                {
                    case TokenKind.BraceL:
                        braceDepth++;
                        break;
                    case TokenKind.BraceR:
                        braceDepth--;
                        break;
                    case TokenKind.ParenL:
                        parenDepth++;
                        break;
                    case TokenKind.ParenR:
                        parenDepth--;
                        break;
                    case TokenKind.String when braceDepth == 0 && parenDepth == 0:
                        return true;
                    case TokenKind.String when braceDepth == 0 && parenDepth == 1
                        && i + 1 < tokens.Count && tokens[i + 1].TokenKind == TokenKind.Dollar:
                        return true;
                }
            }
        }
        catch (GraphQLSyntaxException)
        {
            return false;
        }

        return false;
    }

    private static string PerturbDocument(string source, Random rng)
    {
        string[] parts = source.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return source;
        }

        List<string> list = [.. parts];
        int op = rng.Next(3);
        int idx = rng.Next(list.Count);
        switch (op)
        {
            case 0:
                list.RemoveAt(idx);
                break;
            case 1:
                list.Insert(idx, PerturbationTokens[rng.Next(PerturbationTokens.Length)]);
                break;
            default:
                list[idx] = PerturbationTokens[rng.Next(PerturbationTokens.Length)];
                break;
        }

        return string.Join(' ', list);
    }

    private static string GenerateDocumentText(Random rng, bool injectTrivia)
    {
        StringBuilder sb = new();
        int defCount = rng.Next(1, 4);

        if (defCount == 1 && rng.Next(2) == 0)
        {
            AppendSelectionSet(sb, rng, depth: 0, injectTrivia);
            return sb.ToString();
        }

        for (int i = 0; i < defCount; i++)
        {
            if (i > 0)
            {
                AppendSep(sb, rng, injectTrivia);
            }

            if (i > 0 && rng.Next(3) == 0)
            {
                sb.Append("fragment Frag").Append(i).Append(" on ")
                    .Append(TypeNames[rng.Next(TypeNames.Length)]);
                AppendDirectives(sb, rng, isConst: false, maxCount: 1, injectTrivia);
                AppendSelectionSet(sb, rng, depth: 0, injectTrivia);
            }
            else
            {
                sb.Append(rng.Next(2) == 0 ? "query" : "mutation");
                if (rng.Next(2) == 0)
                {
                    sb.Append(" Op").Append(i);
                }

                int varCount = rng.Next(0, 3);
                if (varCount > 0)
                {
                    sb.Append('(');
                    for (int v = 0; v < varCount; v++)
                    {
                        if (v > 0)
                        {
                            AppendSep(sb, rng, injectTrivia);
                        }

                        sb.Append("$v").Append(v).Append(" : ");
                        AppendType(sb, rng, depth: 0);
                        if (rng.Next(2) == 0)
                        {
                            sb.Append(" = ");
                            AppendValue(sb, rng, isConst: true, depth: 0, injectTrivia);
                        }

                        AppendDirectives(sb, rng, isConst: true, maxCount: 1, injectTrivia);
                    }

                    sb.Append(')');
                }

                AppendDirectives(sb, rng, isConst: false, maxCount: 2, injectTrivia);
                AppendSelectionSet(sb, rng, depth: 0, injectTrivia);
            }
        }

        return sb.ToString();
    }

    private static void AppendType(StringBuilder sb, Random rng, int depth)
    {
        if (depth < 2 && rng.Next(3) == 0)
        {
            sb.Append('[');
            AppendType(sb, rng, depth + 1);
            sb.Append(']');
        }
        else
        {
            sb.Append(TypeNames[rng.Next(TypeNames.Length)]);
        }

        if (rng.Next(2) == 0)
        {
            sb.Append('!');
        }
    }

    private static void AppendSelectionSet(StringBuilder sb, Random rng, int depth, bool injectTrivia)
    {
        sb.Append(" { ");
        int count = rng.Next(1, 4);
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                AppendSep(sb, rng, injectTrivia);
            }

            int choice = rng.Next(5);
            if (choice == 0)
            {
                sb.Append("...Frag0");
                AppendDirectives(sb, rng, isConst: false, maxCount: 1, injectTrivia);
            }
            else if (choice == 1 && depth < 2)
            {
                sb.Append("...");
                if (rng.Next(2) == 0)
                {
                    sb.Append(" on ").Append(TypeNames[rng.Next(TypeNames.Length)]);
                }

                AppendDirectives(sb, rng, isConst: false, maxCount: 1, injectTrivia);
                AppendSelectionSet(sb, rng, depth + 1, injectTrivia);
            }
            else
            {
                if (rng.Next(2) == 0)
                {
                    sb.Append(AliasNames[rng.Next(AliasNames.Length)]).Append('_').Append(i).Append(" : ");
                }

                sb.Append(FieldNames[rng.Next(FieldNames.Length)]);
                AppendArguments(sb, rng, isConst: false, maxCount: 2, injectTrivia);
                AppendDirectives(sb, rng, isConst: false, maxCount: 1, injectTrivia);
                if (depth < 2 && rng.Next(3) == 0)
                {
                    AppendSelectionSet(sb, rng, depth + 1, injectTrivia);
                }
            }
        }

        sb.Append(" } ");
    }

    private static void AppendArguments(StringBuilder sb, Random rng, bool isConst, int maxCount, bool injectTrivia)
    {
        int count = rng.Next(0, maxCount + 1);
        if (count == 0)
        {
            return;
        }

        sb.Append(" ( ");
        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                AppendSep(sb, rng, injectTrivia);
            }

            sb.Append("arg").Append(i).Append(" : ");
            AppendValue(sb, rng, isConst, depth: 0, injectTrivia);
        }

        sb.Append(" ) ");
    }

    private static void AppendDirectives(StringBuilder sb, Random rng, bool isConst, int maxCount, bool injectTrivia)
    {
        int count = rng.Next(0, maxCount + 1);
        for (int i = 0; i < count; i++)
        {
            sb.Append(" @dir").Append(i);
            AppendArguments(sb, rng, isConst, maxCount: 1, injectTrivia);
        }
    }

    private static void AppendValue(StringBuilder sb, Random rng, bool isConst, int depth, bool injectTrivia)
    {
        int maxChoice = depth < 2 ? 9 : 7;
        int choice = rng.Next(isConst ? 1 : 0, maxChoice);

        switch (choice)
        {
            case 0:
                sb.Append("$v0");
                break;
            case 1:
                sb.Append(rng.Next(-100, 100).ToString(CultureInfo.InvariantCulture));
                break;
            case 2:
                sb.Append(CultureInfo.InvariantCulture, $"{rng.Next(-50, 50)}.{rng.Next(0, 99)}");
                break;
            case 3:
                sb.Append(CultureInfo.InvariantCulture, $"\"str_{rng.Next(0, 100)}\"");
                break;
            case 4:
                sb.Append(rng.Next(2) == 0 ? "true" : "false");
                break;
            case 5:
                sb.Append("null");
                break;
            case 6:
                sb.Append(EnumNames[rng.Next(EnumNames.Length)]);
                break;
            case 7:
                sb.Append(" [ ");
                int len = rng.Next(0, 3);
                for (int i = 0; i < len; i++)
                {
                    if (i > 0)
                    {
                        AppendSep(sb, rng, injectTrivia);
                    }

                    AppendValue(sb, rng, isConst, depth + 1, injectTrivia);
                }

                sb.Append(" ] ");
                break;
            default:
                sb.Append(" { ");
                int fields = rng.Next(0, 3);
                for (int i = 0; i < fields; i++)
                {
                    if (i > 0)
                    {
                        AppendSep(sb, rng, injectTrivia);
                    }

                    sb.Append("k").Append(i).Append(" : ");
                    AppendValue(sb, rng, isConst, depth + 1, injectTrivia);
                }

                sb.Append(" } ");
                break;
        }
    }

    private static void AppendSep(StringBuilder sb, Random rng, bool injectTrivia)
    {
        sb.Append(injectTrivia ? TriviaPool[rng.Next(TriviaPool.Length)] : " ");
    }

    private static string CanonicalizeHazelnut(DocumentNode doc) =>
        string.Join(";", doc.Definitions.Select(CanonicalizeHazelnutDef));

    private static string CanonicalizeHazelnutDef(IDefinitionNode def) => def switch
    {
        OperationDefinitionNode op =>
            $"Op({op.Operation},{op.Name ?? "_"},[{string.Join(",", op.VariableDefinitions.Select(CanonicalizeHazelnutVar))}],[{string.Join(",", op.Directives.Select(CanonicalizeHazelnutDir))}],{CanonicalizeHazelnutSet(op.SelectionSet)})",
        FragmentDefinitionNode frag =>
            $"Frag({frag.Name},{frag.TypeCondition.Name},[{string.Join(",", frag.Directives.Select(CanonicalizeHazelnutDir))}],{CanonicalizeHazelnutSet(frag.SelectionSet)})",
        _ => throw new InvalidOperationException("Unsupported definition.")
    };

    private static string CanonicalizeHazelnutVar(VariableDefinitionNode v)
    {
        string defVal = v.DefaultValue is null ? "_" : CanonicalizeHazelnutVal(v.DefaultValue);
        return $"${v.Name}:{CanonicalizeHazelnutType(v.Type)}={defVal}[{string.Join(",", v.Directives.Select(CanonicalizeHazelnutDir))}]";
    }

    private static string CanonicalizeHazelnutType(TypeNode type) => type switch
    {
        NamedTypeNode n => n.Name,
        ListTypeNode l => $"[{CanonicalizeHazelnutType(l.ElementType)}]",
        NonNullTypeNode nn => $"{CanonicalizeHazelnutType(nn.InnerType)}!",
        _ => throw new InvalidOperationException("Unsupported type.")
    };

    private static string CanonicalizeHazelnutSet(SelectionSetNode set) =>
        $"{{{string.Join(",", set.Selections.Select(CanonicalizeHazelnutSel))}}}";

    private static string CanonicalizeHazelnutSel(ISelectionNode sel) => sel switch
    {
        FieldNode f =>
            $"Field({f.Alias ?? "_"},{f.Name},[{string.Join(",", f.Arguments.Select(a => $"{a.Name}:{CanonicalizeHazelnutVal(a.Value)}"))}],[{string.Join(",", f.Directives.Select(CanonicalizeHazelnutDir))}],{(f.SelectionSet is null ? "_" : CanonicalizeHazelnutSet(f.SelectionSet))})",
        FragmentSpreadNode s =>
            $"Spread({s.Name},[{string.Join(",", s.Directives.Select(CanonicalizeHazelnutDir))}])",
        InlineFragmentNode i =>
            $"Inline({i.TypeCondition?.Name ?? "_"},[{string.Join(",", i.Directives.Select(CanonicalizeHazelnutDir))}],{CanonicalizeHazelnutSet(i.SelectionSet)})",
        _ => throw new InvalidOperationException("Unsupported selection.")
    };

    private static string CanonicalizeHazelnutDir(DirectiveNode dir) =>
        $"@{dir.Name}({string.Join(",", dir.Arguments.Select(a => $"{a.Name}:{CanonicalizeHazelnutVal(a.Value)}"))})";

    private static string CanonicalizeHazelnutVal(ValueNode val) => val switch
    {
        VariableNode v => $"${v.Name}",
        IntValueNode i => $"Int({i.Value})",
        FloatValueNode f => $"Float({f.Value})",
        StringValueNode s => $"Str({s.Value})",
        BooleanValueNode b => $"Bool({b.Value})",
        NullValueNode => "Null",
        EnumValueNode e => $"Enum({e.Value})",
        ListValueNode l => $"[{string.Join(",", l.Values.Select(CanonicalizeHazelnutVal))}]",
        ObjectValueNode o => $"{{{string.Join(",", o.Fields.Select(f => $"{f.Name}:{CanonicalizeHazelnutVal(f.Value)}"))}}}",
        _ => throw new InvalidOperationException("Unsupported value.")
    };

    private static string CanonicalizeReference(HC.DocumentNode doc) =>
        string.Join(";", doc.Definitions.Select(CanonicalizeRefDef));

    private static string CanonicalizeRefDef(HC.IDefinitionNode def) => def switch
    {
        HC.OperationDefinitionNode op =>
            $"Op({op.Operation},{op.Name?.Value ?? "_"},[{string.Join(",", op.VariableDefinitions.Select(CanonicalizeRefVar))}],[{string.Join(",", op.Directives.Select(CanonicalizeRefDir))}],{CanonicalizeRefSet(op.SelectionSet)})",
        HC.FragmentDefinitionNode frag =>
            $"Frag({frag.Name.Value},{frag.TypeCondition.Name.Value},[{string.Join(",", frag.Directives.Select(CanonicalizeRefDir))}],{CanonicalizeRefSet(frag.SelectionSet)})",
        _ => throw new InvalidOperationException("Unsupported reference definition.")
    };

    private static string CanonicalizeRefVar(HC.VariableDefinitionNode v)
    {
        string defVal = v.DefaultValue is null ? "_" : CanonicalizeRefVal(v.DefaultValue);
        return $"${v.Variable.Name.Value}:{CanonicalizeRefType(v.Type)}={defVal}[{string.Join(",", v.Directives.Select(CanonicalizeRefDir))}]";
    }

    private static string CanonicalizeRefType(HC.ITypeNode type) => type switch
    {
        HC.NamedTypeNode n => n.Name.Value,
        HC.ListTypeNode l => $"[{CanonicalizeRefType(l.Type)}]",
        HC.NonNullTypeNode nn => $"{CanonicalizeRefType(nn.Type)}!",
        _ => throw new InvalidOperationException("Unsupported reference type.")
    };

    private static string CanonicalizeRefSet(HC.SelectionSetNode set) =>
        $"{{{string.Join(",", set.Selections.Select(CanonicalizeRefSel))}}}";

    private static string CanonicalizeRefSel(HC.ISelectionNode sel) => sel switch
    {
        HC.FieldNode f =>
            $"Field({f.Alias?.Value ?? "_"},{f.Name.Value},[{string.Join(",", f.Arguments.Select(a => $"{a.Name.Value}:{CanonicalizeRefVal(a.Value)}"))}],[{string.Join(",", f.Directives.Select(CanonicalizeRefDir))}],{(f.SelectionSet is null ? "_" : CanonicalizeRefSet(f.SelectionSet))})",
        HC.FragmentSpreadNode s =>
            $"Spread({s.Name.Value},[{string.Join(",", s.Directives.Select(CanonicalizeRefDir))}])",
        HC.InlineFragmentNode i =>
            $"Inline({i.TypeCondition?.Name.Value ?? "_"},[{string.Join(",", i.Directives.Select(CanonicalizeRefDir))}],{CanonicalizeRefSet(i.SelectionSet)})",
        _ => throw new InvalidOperationException("Unsupported reference selection.")
    };

    private static string CanonicalizeRefDir(HC.DirectiveNode dir) =>
        $"@{dir.Name.Value}({string.Join(",", dir.Arguments.Select(a => $"{a.Name.Value}:{CanonicalizeRefVal(a.Value)}"))})";

    private static string CanonicalizeRefVal(HC.IValueNode val) => val switch
    {
        HC.VariableNode v => $"${v.Name.Value}",
        HC.IntValueNode i => $"Int({i.Value})",
        HC.FloatValueNode f => $"Float({f.Value})",
        HC.StringValueNode s => $"Str({s.Value})",
        HC.BooleanValueNode b => $"Bool({b.Value})",
        HC.NullValueNode => "Null",
        HC.EnumValueNode e => $"Enum({e.Value})",
        HC.ListValueNode l => $"[{string.Join(",", l.Items.Select(CanonicalizeRefVal))}]",
        HC.ObjectValueNode o => $"{{{string.Join(",", o.Fields.Select(f => $"{f.Name.Value}:{CanonicalizeRefVal(f.Value)}"))}}}",
        _ => throw new InvalidOperationException("Unsupported reference value.")
    };
}
