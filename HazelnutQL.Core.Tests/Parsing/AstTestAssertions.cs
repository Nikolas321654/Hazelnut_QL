using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Tests.Parsing;

internal static class AstTestAssertions
{
    public static void AssertValidDocument(string source, DocumentNode document)
    {
        Assert.NotNull(document);
        Assert.NotEmpty(document.Definitions);
        AssertNodeLocation(source, document);

        AssertSpanChain(document.Location, document.Definitions);
        foreach (IDefinitionNode definition in document.Definitions)
        {
            AssertDefinition(source, definition, document.Location);
        }
    }

    public static GraphQLSyntaxException AssertSyntaxError(
        string source,
        string expectedMessageFragment,
        int expectedLine,
        int expectedColumn,
        int? expectedStart = null,
        int maxDepth = Parser.DefaultMaxDepth)
    {
        GraphQLSyntaxException ex = Assert.Throws<GraphQLSyntaxException>(() => Parser.Parse(source, maxDepth));

        Assert.StartsWith("Syntax Error: ", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith($"({expectedLine}:{expectedColumn})", ex.Message, StringComparison.Ordinal);
        Assert.Contains(expectedMessageFragment, ex.Message, StringComparison.Ordinal);
        Assert.Equal(expectedLine, ex.Location.Line);
        Assert.Equal(expectedColumn, ex.Location.Column);
        if (expectedStart.HasValue)
        {
            Assert.Equal(expectedStart.Value, ex.Location.Start);
        }

        return ex;
    }

    private static void AssertDefinition(string source, IDefinitionNode definition, SourceLocation parentLocation)
    {
        ASTNode node = Assert.IsAssignableFrom<ASTNode>(definition);
        AssertChildLocation(source, node, parentLocation);

        switch (definition)
        {
            case OperationDefinitionNode operation:
                AssertSpanChain(operation.Location, operation.VariableDefinitions);
                foreach (VariableDefinitionNode variable in operation.VariableDefinitions)
                {
                    AssertVariableDefinition(source, variable, operation.Location);
                }

                AssertDirectives(source, operation.Directives, operation.Location);
                AssertSelectionSet(source, operation.SelectionSet, operation.Location);
                break;

            case FragmentDefinitionNode fragment:
                AssertType(source, fragment.TypeCondition, fragment.Location);
                AssertDirectives(source, fragment.Directives, fragment.Location);
                AssertSelectionSet(source, fragment.SelectionSet, fragment.Location);
                break;

            default:
                Assert.Fail($"Unexpected definition node type: {definition.GetType().Name}");
                break;
        }
    }

    private static void AssertVariableDefinition(string source, VariableDefinitionNode variable, SourceLocation parentLocation)
    {
        AssertChildLocation(source, variable, parentLocation);
        AssertType(source, variable.Type, variable.Location);
        if (variable.DefaultValue is not null)
        {
            AssertValue(source, variable.DefaultValue, variable.Location);
        }

        AssertDirectives(source, variable.Directives, variable.Location);
    }

    private static void AssertType(string source, TypeNode type, SourceLocation parentLocation)
    {
        AssertChildLocation(source, type, parentLocation);

        switch (type)
        {
            case NamedTypeNode:
                break;

            case ListTypeNode listType:
                AssertType(source, listType.ElementType, listType.Location);
                break;

            case NonNullTypeNode nonNullType:
                AssertType(source, nonNullType.InnerType, nonNullType.Location);
                break;

            default:
                Assert.Fail($"Unexpected type node: {type.GetType().Name}");
                break;
        }
    }

    private static void AssertSelectionSet(string source, SelectionSetNode selectionSet, SourceLocation parentLocation)
    {
        AssertChildLocation(source, selectionSet, parentLocation);
        Assert.NotEmpty(selectionSet.Selections);
        AssertSpanChain(selectionSet.Location, selectionSet.Selections);

        foreach (ISelectionNode selection in selectionSet.Selections)
        {
            AssertSelection(source, selection, selectionSet.Location);
        }
    }

    private static void AssertSelection(string source, ISelectionNode selection, SourceLocation parentLocation)
    {
        ASTNode node = Assert.IsAssignableFrom<ASTNode>(selection);
        AssertChildLocation(source, node, parentLocation);

        switch (selection)
        {
            case FieldNode field:
                AssertArguments(source, field.Arguments, field.Location);
                AssertDirectives(source, field.Directives, field.Location);
                if (field.SelectionSet is not null)
                {
                    AssertSelectionSet(source, field.SelectionSet, field.Location);
                }

                break;

            case FragmentSpreadNode spread:
                AssertDirectives(source, spread.Directives, spread.Location);
                break;

            case InlineFragmentNode inlineFragment:
                if (inlineFragment.TypeCondition is not null)
                {
                    AssertType(source, inlineFragment.TypeCondition, inlineFragment.Location);
                }

                AssertDirectives(source, inlineFragment.Directives, inlineFragment.Location);
                AssertSelectionSet(source, inlineFragment.SelectionSet, inlineFragment.Location);
                break;

            default:
                Assert.Fail($"Unexpected selection node type: {selection.GetType().Name}");
                break;
        }
    }

    private static void AssertArguments(string source, IReadOnlyList<ArgumentNode> arguments, SourceLocation parentLocation)
    {
        AssertSpanChain(parentLocation, arguments);
        foreach (ArgumentNode argument in arguments)
        {
            AssertChildLocation(source, argument, parentLocation);
            AssertValue(source, argument.Value, argument.Location);
        }
    }

    private static void AssertDirectives(string source, IReadOnlyList<DirectiveNode> directives, SourceLocation parentLocation)
    {
        AssertSpanChain(parentLocation, directives);
        foreach (DirectiveNode directive in directives)
        {
            AssertChildLocation(source, directive, parentLocation);
            AssertArguments(source, directive.Arguments, directive.Location);
        }
    }

    private static void AssertValue(string source, ValueNode value, SourceLocation parentLocation)
    {
        AssertChildLocation(source, value, parentLocation);

        switch (value)
        {
            case VariableNode:
            case IntValueNode:
            case FloatValueNode:
            case StringValueNode:
            case BooleanValueNode:
            case NullValueNode:
            case EnumValueNode:
                break;

            case ListValueNode listValue:
                AssertSpanChain(listValue.Location, listValue.Values);
                foreach (ValueNode item in listValue.Values)
                {
                    AssertValue(source, item, listValue.Location);
                }

                break;

            case ObjectValueNode objectValue:
                AssertSpanChain(objectValue.Location, objectValue.Fields);
                foreach (ObjectFieldNode field in objectValue.Fields)
                {
                    AssertChildLocation(source, field, objectValue.Location);
                    AssertValue(source, field.Value, field.Location);
                }

                break;

            default:
                Assert.Fail($"Unexpected value node type: {value.GetType().Name}");
                break;
        }
    }

    private static void AssertChildLocation(string source, ASTNode child, SourceLocation parentLocation)
    {
        AssertNodeLocation(source, child);
        Assert.True(
            parentLocation.Start <= child.Location.Start && child.Location.End <= parentLocation.End,
            $"Child {child.GetType().Name} span [{child.Location.Start}..{child.Location.End}] is outside parent [{parentLocation.Start}..{parentLocation.End}].");
    }

    private static void AssertNodeLocation(string source, ASTNode node)
    {
        Assert.True(node.Location.Line >= 1, $"{node.GetType().Name} has invalid line {node.Location.Line}.");
        Assert.True(node.Location.Column >= 1, $"{node.GetType().Name} has invalid column {node.Location.Column}.");
        Assert.True(
            0 <= node.Location.Start && node.Location.Start <= node.Location.End && node.Location.End <= source.Length,
            $"{node.GetType().Name} span [{node.Location.Start}..{node.Location.End}] is out of bounds for source length {source.Length}.");
    }

    private static void AssertSpanChain<T>(SourceLocation parentLocation, IReadOnlyList<T> items)
    {
        int previousEnd = parentLocation.Start;
        foreach (T item in items)
        {
            ASTNode node = Assert.IsAssignableFrom<ASTNode>(item);
            Assert.True(
                previousEnd <= node.Location.Start,
                $"Sibling {node.GetType().Name} starts at {node.Location.Start}, overlapping previous end {previousEnd}.");
            previousEnd = node.Location.End;
        }
    }
}
