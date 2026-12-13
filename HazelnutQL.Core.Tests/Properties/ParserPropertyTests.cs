using System.Globalization;
using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Tests.Parsing;

namespace HazelnutQL.Core.Tests.Properties;

public class ParserPropertyTests
{
    private static readonly string[] FieldNames = ["id", "name", "email", "age", "score", "status", "items", "node"];
    private static readonly string[] AliasNames = ["a1", "b2", "customName", "renamed", "alt"];
    private static readonly string[] TypeNames = ["Int", "Float", "String", "Boolean", "ID", "User", "Item"];
    private static readonly string[] EnumNames = ["ACTIVE", "PENDING", "NORTH", "SOUTH"];
    private static readonly string[] TriviaSeparators = [" ", "\t", ",", "\n", "\r\n", "\r", " # comment\n", " , # note\r"];

    [Property(MaxTest = 100)]
    public bool Parse_ArbitraryInput_OnlyEverThrowsGraphQLSyntaxException(string? input)
    {
        try
        {
            Parser.Parse(input ?? string.Empty);
            return true;
        }
        catch (GraphQLSyntaxException)
        {
            return true;
        }
    }

    [Property(MaxTest = 60)]
    public bool Parse_GeneratedDocument_RoundTripsNormalizedAstAndMaintainsSpanInvariants(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        DocumentNode model = GenerateDocumentModel(rng);

        string compactSource = PrintDocument(model, rng, injectTrivia: false);
        string spacedSource = PrintDocument(model, rng, injectTrivia: true);

        DocumentNode compactAst = Parser.Parse(compactSource);
        DocumentNode spacedAst = Parser.Parse(spacedSource);

        AstTestAssertions.AssertValidDocument(compactSource, compactAst);
        AstTestAssertions.AssertValidDocument(spacedSource, spacedAst);

        string expectedCanonical = CanonicalizeDocument(model);
        string compactCanonical = CanonicalizeDocument(compactAst);
        string spacedCanonical = CanonicalizeDocument(spacedAst);

        return expectedCanonical == compactCanonical && compactCanonical == spacedCanonical;
    }

    [Property(MaxTest = 80)]
    public bool Parse_NestingDepth_ExactBoundaryHoldsAcrossAllFourConstructs(
        PositiveInt maxDepthGen,
        PositiveInt depthGen,
        byte kindSelector)
    {
        int maxDepth = (maxDepthGen.Get % 16) + 1;
        int depth = (depthGen.Get % 20) + 1;
        int kind = kindSelector % 4;

        string source = kind switch
        {
            0 => string.Concat(Enumerable.Repeat("{ a", depth)) + " x" + string.Concat(Enumerable.Repeat(" }", depth)),
            1 => "query Q($x: " + new string('[', depth - 1) + "Int" + new string(']', depth - 1) + ") { a }",
            2 => "{ f(a: " + new string('[', Math.Max(0, depth - 1)) + "1" + new string(']', Math.Max(0, depth - 1)) + ") }",
            _ => "{ f(a: " + string.Concat(Enumerable.Repeat("{ k: ", Math.Max(0, depth - 1))) + "1" + string.Concat(Enumerable.Repeat(" }", Math.Max(0, depth - 1))) + ") }"
        };

        if (depth <= maxDepth)
        {
            DocumentNode doc = Parser.Parse(source, maxDepth);
            AstTestAssertions.AssertValidDocument(source, doc);
            return true;
        }

        try
        {
            Parser.Parse(source, maxDepth);
            return false;
        }
        catch (GraphQLSyntaxException ex)
        {
            return ex.Message.Contains($"Maximum nesting depth of {maxDepth} exceeded.", StringComparison.Ordinal);
        }
    }

    [Property(MaxTest = 60)]
    public Property Parse_NestedValueContainingVariable_RejectedInConstPositionsAndAcceptedInNonConstPositions(DoNotSize<int> seedWrapper)
    {
        Random rng = new(seedWrapper.Item);
        int nestingDepth = rng.Next(0, 4);
        string valueText = BuildNestedVariableExpression(rng, depth: nestingDepth);

        string defaultQuery = $"query Q($x: Input = {valueText}) {{ a }}";
        string varDirectiveQuery = $"query Q($x: Int @dir(arg: {valueText})) {{ a }}";
        string nonConstQuery = $"query Q($v: Int) {{ a(arg: {valueText}) @dir(arg: {valueText}) }}";

        bool defaultRejected = ThrowsVariableInConstError(defaultQuery);
        bool directiveRejected = ThrowsVariableInConstError(varDirectiveQuery);

        DocumentNode validDoc = Parser.Parse(nonConstQuery);
        AstTestAssertions.AssertValidDocument(nonConstQuery, validDoc);

        return (defaultRejected && directiveRejected)
            .ToProperty()
            .Classify(nestingDepth > 0, "nested-variable");
    }

    private static bool ThrowsVariableInConstError(string source)
    {
        try
        {
            Parser.Parse(source);
            return false;
        }
        catch (GraphQLSyntaxException ex)
        {
            return ex.Message.Contains("Unexpected variable in a constant value.", StringComparison.Ordinal);
        }
    }

    private static string BuildNestedVariableExpression(Random rng, int depth)
    {
        if (depth <= 0)
        {
            return "$v";
        }

        string inner = BuildNestedVariableExpression(rng, depth - 1);
        return rng.Next(2) == 0
            ? $"[1, {inner}, \"ok\"]"
            : $"{{ a: true, nested: {inner} }}";
    }

    private static DocumentNode GenerateDocumentModel(Random rng)
    {
        int defCount = rng.Next(1, 4);
        List<IDefinitionNode> definitions = [];

        if (defCount == 1 && rng.Next(2) == 0)
        {
            definitions.Add(new OperationDefinitionNode
            {
                Operation = OperationType.Query,
                SelectionSet = GenerateSelectionSet(rng, depth: 0)
            });
            return new DocumentNode { Definitions = definitions };
        }

        for (int i = 0; i < defCount; i++)
        {
            if (i > 0 && rng.Next(3) == 0)
            {
                definitions.Add(GenerateFragmentDefinition(rng, i));
            }
            else
            {
                definitions.Add(GenerateOperationDefinition(rng, i));
            }
        }

        return new DocumentNode { Definitions = definitions };
    }

    private static OperationDefinitionNode GenerateOperationDefinition(Random rng, int index)
    {
        OperationType opType = rng.Next(2) == 0 ? OperationType.Query : OperationType.Mutation;
        string? name = rng.Next(2) == 0 ? $"Op{index}" : null;

        int varCount = rng.Next(0, 3);
        List<VariableDefinitionNode> variables = [];
        for (int i = 0; i < varCount; i++)
        {
            variables.Add(new VariableDefinitionNode
            {
                Name = $"v{i}",
                Type = GenerateType(rng, depth: 0),
                DefaultValue = rng.Next(2) == 0 ? GenerateValue(rng, isConst: true, depth: 0) : null,
                Directives = GenerateDirectives(rng, isConst: true, maxCount: 1)
            });
        }

        return new OperationDefinitionNode
        {
            Operation = opType,
            Name = name,
            VariableDefinitions = variables,
            Directives = GenerateDirectives(rng, isConst: false, maxCount: 2),
            SelectionSet = GenerateSelectionSet(rng, depth: 0)
        };
    }

    private static FragmentDefinitionNode GenerateFragmentDefinition(Random rng, int index)
    {
        return new FragmentDefinitionNode
        {
            Name = $"Frag{index}",
            TypeCondition = new NamedTypeNode { Name = TypeNames[rng.Next(TypeNames.Length)] },
            Directives = GenerateDirectives(rng, isConst: false, maxCount: 1),
            SelectionSet = GenerateSelectionSet(rng, depth: 0)
        };
    }

    private static TypeNode GenerateType(Random rng, int depth)
    {
        TypeNode inner = depth < 2 && rng.Next(3) == 0
            ? new ListTypeNode { ElementType = GenerateType(rng, depth + 1) }
            : new NamedTypeNode { Name = TypeNames[rng.Next(TypeNames.Length)] };

        return rng.Next(2) == 0 ? new NonNullTypeNode { InnerType = inner } : inner;
    }

    private static SelectionSetNode GenerateSelectionSet(Random rng, int depth)
    {
        int count = rng.Next(1, 4);
        List<ISelectionNode> selections = [];
        for (int i = 0; i < count; i++)
        {
            int choice = rng.Next(5);
            if (choice == 0)
            {
                selections.Add(new FragmentSpreadNode
                {
                    Name = "Frag0",
                    Directives = GenerateDirectives(rng, isConst: false, maxCount: 1)
                });
            }
            else if (choice == 1 && depth < 2)
            {
                NamedTypeNode? typeCondition = rng.Next(2) == 0
                    ? new NamedTypeNode { Name = TypeNames[rng.Next(TypeNames.Length)] }
                    : null;
                selections.Add(new InlineFragmentNode
                {
                    TypeCondition = typeCondition,
                    Directives = GenerateDirectives(rng, isConst: false, maxCount: 1),
                    SelectionSet = GenerateSelectionSet(rng, depth + 1)
                });
            }
            else
            {
                string fieldName = FieldNames[rng.Next(FieldNames.Length)];
                string? alias = rng.Next(2) == 0 ? $"{AliasNames[rng.Next(AliasNames.Length)]}_{i}" : null;
                SelectionSetNode? nested = depth < 2 && rng.Next(3) == 0
                    ? GenerateSelectionSet(rng, depth + 1)
                    : null;
                selections.Add(new FieldNode
                {
                    Alias = alias,
                    Name = fieldName,
                    Arguments = GenerateArguments(rng, isConst: false, maxCount: 2),
                    Directives = GenerateDirectives(rng, isConst: false, maxCount: 1),
                    SelectionSet = nested
                });
            }
        }

        return new SelectionSetNode { Selections = selections };
    }

    private static List<ArgumentNode> GenerateArguments(Random rng, bool isConst, int maxCount)
    {
        int count = rng.Next(0, maxCount + 1);
        List<ArgumentNode> args = [];
        for (int i = 0; i < count; i++)
        {
            args.Add(new ArgumentNode
            {
                Name = $"arg{i}",
                Value = GenerateValue(rng, isConst, depth: 0)
            });
        }

        return args;
    }

    private static List<DirectiveNode> GenerateDirectives(Random rng, bool isConst, int maxCount)
    {
        int count = rng.Next(0, maxCount + 1);
        List<DirectiveNode> directives = [];
        for (int i = 0; i < count; i++)
        {
            directives.Add(new DirectiveNode
            {
                Name = $"dir{i}",
                Arguments = GenerateArguments(rng, isConst, maxCount: 1)
            });
        }

        return directives;
    }

    private static ValueNode GenerateValue(Random rng, bool isConst, int depth)
    {
        int maxChoice = depth < 2 ? 9 : 7;
        int choice = rng.Next(isConst ? 1 : 0, maxChoice);

        switch (choice)
        {
            case 0:
                return new VariableNode { Name = "v0" };
            case 1:
                return new IntValueNode { Value = rng.Next(-100, 100).ToString(CultureInfo.InvariantCulture) };
            case 2:
                return new FloatValueNode { Value = $"{rng.Next(-50, 50)}.{rng.Next(0, 99)}" };
            case 3:
                return new StringValueNode { Value = $"str_{rng.Next(0, 100)}" };
            case 4:
                return new BooleanValueNode { Value = rng.Next(2) == 0 };
            case 5:
                return new NullValueNode();
            case 6:
                return new EnumValueNode { Value = EnumNames[rng.Next(EnumNames.Length)] };
            case 7:
                int listLen = rng.Next(0, 3);
                List<ValueNode> values = [];
                for (int i = 0; i < listLen; i++)
                {
                    values.Add(GenerateValue(rng, isConst, depth + 1));
                }

                return new ListValueNode { Values = values };
            default:
                int fieldLen = rng.Next(0, 3);
                List<ObjectFieldNode> fields = [];
                for (int i = 0; i < fieldLen; i++)
                {
                    fields.Add(new ObjectFieldNode
                    {
                        Name = $"k{i}",
                        Value = GenerateValue(rng, isConst, depth + 1)
                    });
                }

                return new ObjectValueNode { Fields = fields };
        }
    }

    private static string PrintDocument(DocumentNode doc, Random rng, bool injectTrivia)
    {
        StringBuilder sb = new();
        for (int i = 0; i < doc.Definitions.Count; i++)
        {
            if (i > 0)
            {
                AppendSep(sb, rng, injectTrivia);
            }

            PrintDefinition(sb, doc.Definitions[i], rng, injectTrivia);
        }

        return sb.ToString();
    }

    private static void PrintDefinition(StringBuilder sb, IDefinitionNode def, Random rng, bool injectTrivia)
    {
        switch (def)
        {
            case OperationDefinitionNode op:
                bool isShorthand = op.Operation == OperationType.Query
                    && op.Name is null
                    && op.VariableDefinitions.Count == 0
                    && op.Directives.Count == 0;
                if (!isShorthand)
                {
                    sb.Append(op.Operation == OperationType.Query ? "query" : "mutation");
                    if (op.Name is not null)
                    {
                        sb.Append(' ').Append(op.Name);
                    }

                    if (op.VariableDefinitions.Count > 0)
                    {
                        sb.Append('(');
                        for (int i = 0; i < op.VariableDefinitions.Count; i++)
                        {
                            if (i > 0)
                            {
                                AppendSep(sb, rng, injectTrivia);
                            }

                            VariableDefinitionNode v = op.VariableDefinitions[i];
                            sb.Append('$').Append(v.Name).Append(':');
                            PrintType(sb, v.Type);
                            if (v.DefaultValue is not null)
                            {
                                sb.Append('=');
                                PrintValue(sb, v.DefaultValue, rng, injectTrivia);
                            }

                            PrintDirectives(sb, v.Directives, rng, injectTrivia);
                        }

                        sb.Append(')');
                    }

                    PrintDirectives(sb, op.Directives, rng, injectTrivia);
                }

                PrintSelectionSet(sb, op.SelectionSet, rng, injectTrivia);
                break;

            case FragmentDefinitionNode frag:
                sb.Append("fragment ").Append(frag.Name).Append(" on ").Append(frag.TypeCondition.Name);
                PrintDirectives(sb, frag.Directives, rng, injectTrivia);
                PrintSelectionSet(sb, frag.SelectionSet, rng, injectTrivia);
                break;
        }
    }

    private static void PrintType(StringBuilder sb, TypeNode type)
    {
        switch (type)
        {
            case NamedTypeNode named:
                sb.Append(named.Name);
                break;
            case ListTypeNode list:
                sb.Append('[');
                PrintType(sb, list.ElementType);
                sb.Append(']');
                break;
            case NonNullTypeNode nonNull:
                PrintType(sb, nonNull.InnerType);
                sb.Append('!');
                break;
        }
    }

    private static void PrintSelectionSet(StringBuilder sb, SelectionSetNode set, Random rng, bool injectTrivia)
    {
        sb.Append('{');
        for (int i = 0; i < set.Selections.Count; i++)
        {
            if (i > 0)
            {
                AppendSep(sb, rng, injectTrivia);
            }

            switch (set.Selections[i])
            {
                case FieldNode field:
                    if (field.Alias is not null)
                    {
                        sb.Append(field.Alias).Append(':');
                    }

                    sb.Append(field.Name);
                    PrintArguments(sb, field.Arguments, rng, injectTrivia);
                    PrintDirectives(sb, field.Directives, rng, injectTrivia);
                    if (field.SelectionSet is not null)
                    {
                        PrintSelectionSet(sb, field.SelectionSet, rng, injectTrivia);
                    }

                    break;

                case FragmentSpreadNode spread:
                    sb.Append("...").Append(spread.Name);
                    PrintDirectives(sb, spread.Directives, rng, injectTrivia);
                    break;

                case InlineFragmentNode inline:
                    sb.Append("...");
                    if (inline.TypeCondition is not null)
                    {
                        sb.Append(" on ").Append(inline.TypeCondition.Name);
                    }

                    PrintDirectives(sb, inline.Directives, rng, injectTrivia);
                    PrintSelectionSet(sb, inline.SelectionSet, rng, injectTrivia);
                    break;
            }
        }

        sb.Append('}');
    }

    private static void PrintArguments(StringBuilder sb, IReadOnlyList<ArgumentNode> args, Random rng, bool injectTrivia)
    {
        if (args.Count == 0)
        {
            return;
        }

        sb.Append('(');
        for (int i = 0; i < args.Count; i++)
        {
            if (i > 0)
            {
                AppendSep(sb, rng, injectTrivia);
            }

            sb.Append(args[i].Name).Append(':');
            PrintValue(sb, args[i].Value, rng, injectTrivia);
        }

        sb.Append(')');
    }

    private static void PrintDirectives(StringBuilder sb, IReadOnlyList<DirectiveNode> directives, Random rng, bool injectTrivia)
    {
        foreach (DirectiveNode dir in directives)
        {
            sb.Append('@').Append(dir.Name);
            PrintArguments(sb, dir.Arguments, rng, injectTrivia);
        }
    }

    private static void PrintValue(StringBuilder sb, ValueNode value, Random rng, bool injectTrivia)
    {
        switch (value)
        {
            case VariableNode v:
                sb.Append('$').Append(v.Name);
                break;
            case IntValueNode i:
                sb.Append(i.Value);
                break;
            case FloatValueNode f:
                sb.Append(f.Value);
                break;
            case StringValueNode s:
                sb.Append('"').Append(s.Value).Append('"');
                break;
            case BooleanValueNode b:
                sb.Append(b.Value ? "true" : "false");
                break;
            case NullValueNode:
                sb.Append("null");
                break;
            case EnumValueNode e:
                sb.Append(e.Value);
                break;
            case ListValueNode list:
                sb.Append('[');
                for (int i = 0; i < list.Values.Count; i++)
                {
                    if (i > 0)
                    {
                        AppendSep(sb, rng, injectTrivia);
                    }

                    PrintValue(sb, list.Values[i], rng, injectTrivia);
                }

                sb.Append(']');
                break;
            case ObjectValueNode obj:
                sb.Append('{');
                for (int i = 0; i < obj.Fields.Count; i++)
                {
                    if (i > 0)
                    {
                        AppendSep(sb, rng, injectTrivia);
                    }

                    sb.Append(obj.Fields[i].Name).Append(':');
                    PrintValue(sb, obj.Fields[i].Value, rng, injectTrivia);
                }

                sb.Append('}');
                break;
        }
    }

    private static void AppendSep(StringBuilder sb, Random rng, bool injectTrivia)
    {
        if (injectTrivia)
        {
            sb.Append(TriviaSeparators[rng.Next(TriviaSeparators.Length)]);
        }
        else
        {
            sb.Append(' ');
        }
    }

    private static string CanonicalizeDocument(DocumentNode doc)
    {
        return string.Join(";", doc.Definitions.Select(CanonicalizeDefinition));
    }

    private static string CanonicalizeDefinition(IDefinitionNode def)
    {
        return def switch
        {
            OperationDefinitionNode op =>
                $"Op({op.Operation},{op.Name ?? "_"},[{string.Join(",", op.VariableDefinitions.Select(CanonicalizeVariable))}],[{string.Join(",", op.Directives.Select(CanonicalizeDirective))}],{CanonicalizeSelectionSet(op.SelectionSet)})",
            FragmentDefinitionNode frag =>
                $"Frag({frag.Name},{frag.TypeCondition.Name},[{string.Join(",", frag.Directives.Select(CanonicalizeDirective))}],{CanonicalizeSelectionSet(frag.SelectionSet)})",
            _ => throw new InvalidOperationException("Unknown definition.")
        };
    }

    private static string CanonicalizeVariable(VariableDefinitionNode v)
    {
        string defVal = v.DefaultValue is null ? "_" : CanonicalizeValue(v.DefaultValue);
        return $"${v.Name}:{CanonicalizeType(v.Type)}={defVal}[{string.Join(",", v.Directives.Select(CanonicalizeDirective))}]";
    }

    private static string CanonicalizeType(TypeNode type)
    {
        return type switch
        {
            NamedTypeNode n => n.Name,
            ListTypeNode l => $"[{CanonicalizeType(l.ElementType)}]",
            NonNullTypeNode nn => $"{CanonicalizeType(nn.InnerType)}!",
            _ => throw new InvalidOperationException("Unknown type.")
        };
    }

    private static string CanonicalizeSelectionSet(SelectionSetNode set)
    {
        return $"{{{string.Join(",", set.Selections.Select(CanonicalizeSelection))}}}";
    }

    private static string CanonicalizeSelection(ISelectionNode sel)
    {
        return sel switch
        {
            FieldNode f =>
                $"Field({f.Alias ?? "_"},{f.Name},[{string.Join(",", f.Arguments.Select(CanonicalizeArgument))}],[{string.Join(",", f.Directives.Select(CanonicalizeDirective))}],{(f.SelectionSet is null ? "_" : CanonicalizeSelectionSet(f.SelectionSet))})",
            FragmentSpreadNode s =>
                $"Spread({s.Name},[{string.Join(",", s.Directives.Select(CanonicalizeDirective))}])",
            InlineFragmentNode i =>
                $"Inline({i.TypeCondition?.Name ?? "_"},[{string.Join(",", i.Directives.Select(CanonicalizeDirective))}],{CanonicalizeSelectionSet(i.SelectionSet)})",
            _ => throw new InvalidOperationException("Unknown selection.")
        };
    }

    private static string CanonicalizeArgument(ArgumentNode arg)
    {
        return $"{arg.Name}:{CanonicalizeValue(arg.Value)}";
    }

    private static string CanonicalizeDirective(DirectiveNode dir)
    {
        return $"@{dir.Name}({string.Join(",", dir.Arguments.Select(CanonicalizeArgument))})";
    }

    private static string CanonicalizeValue(ValueNode value)
    {
        return value switch
        {
            VariableNode v => $"${v.Name}",
            IntValueNode i => $"Int({i.Value})",
            FloatValueNode f => $"Float({f.Value})",
            StringValueNode s => $"Str({s.Value})",
            BooleanValueNode b => $"Bool({b.Value})",
            NullValueNode => "Null",
            EnumValueNode e => $"Enum({e.Value})",
            ListValueNode l => $"[{string.Join(",", l.Values.Select(CanonicalizeValue))}]",
            ObjectValueNode o => $"{{{string.Join(",", o.Fields.Select(f => $"{f.Name}:{CanonicalizeValue(f.Value)}"))}}}",
            _ => throw new InvalidOperationException("Unknown value.")
        };
    }
}
