using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing.Lexer;

namespace HazelnutQL.Core.Tests.AST;

public class AstNodesTests
{
    [Fact]
    public void ASTNode_DefaultLocation_IsZeroInitialized()
    {
        FieldNode field = new() { Name = "id" };

        Assert.Equal(default(SourceLocation), field.Location);
        Assert.Equal(0, field.Location.Line);
        Assert.Equal(0, field.Location.Column);
        Assert.Equal(0, field.Location.Start);
        Assert.Equal(0, field.Location.End);
    }

    [Fact]
    public void ASTNode_ExplicitLocation_IsPreservedAcrossAllConcreteNodes()
    {
        SourceLocation location = new(2, 5, 10, 24);

        NamedTypeNode namedType = new() { Name = "ID", Location = location };
        ListTypeNode listType = new() { ElementType = namedType, Location = location };
        NonNullTypeNode nonNullType = new() { InnerType = listType, Location = location };
        IntValueNode intValue = new() { Value = "1", Location = location };
        ArgumentNode argument = new() { Name = "id", Value = intValue, Location = location };
        DirectiveNode directive = new() { Name = "skip", Arguments = [argument], Location = location };
        VariableDefinitionNode variableDef = new() { Name = "v", Type = nonNullType, Location = location };
        FieldNode field = new() { Name = "id", Location = location };
        FragmentSpreadNode spread = new() { Name = "F", Location = location };
        SelectionSetNode selectionSet = new() { Selections = [field, spread], Location = location };
        InlineFragmentNode inlineFragment = new() { SelectionSet = selectionSet, Location = location };
        OperationDefinitionNode operation = new() { SelectionSet = selectionSet, Location = location };
        FragmentDefinitionNode fragment = new() { Name = "F", TypeCondition = namedType, SelectionSet = selectionSet, Location = location };
        DocumentNode document = new() { Definitions = [operation, fragment], Location = location };
        ObjectFieldNode objectField = new() { Name = "k", Value = intValue, Location = location };
        ObjectValueNode objectValue = new() { Fields = [objectField], Location = location };
        ListValueNode listValue = new() { Values = [objectValue], Location = location };

        Assert.Equal(location, namedType.Location);
        Assert.Equal(location, listType.Location);
        Assert.Equal(location, nonNullType.Location);
        Assert.Equal(location, intValue.Location);
        Assert.Equal(location, argument.Location);
        Assert.Equal(location, directive.Location);
        Assert.Equal(location, variableDef.Location);
        Assert.Equal(location, field.Location);
        Assert.Equal(location, spread.Location);
        Assert.Equal(location, selectionSet.Location);
        Assert.Equal(location, inlineFragment.Location);
        Assert.Equal(location, operation.Location);
        Assert.Equal(location, fragment.Location);
        Assert.Equal(location, document.Location);
        Assert.Equal(location, objectField.Location);
        Assert.Equal(location, objectValue.Location);
        Assert.Equal(location, listValue.Location);
    }

    [Fact]
    public void DocumentNode_DefaultDefinitions_IsEmpty()
    {
        DocumentNode document = new();

        Assert.Empty(document.Definitions);
    }

    [Fact]
    public void DocumentNode_ExplicitDefinitions_PreservesOrder()
    {
        OperationDefinitionNode op = new() { SelectionSet = new SelectionSetNode() };
        FragmentDefinitionNode frag = new()
        {
            Name = "UserFields",
            TypeCondition = new NamedTypeNode { Name = "User" },
            SelectionSet = new SelectionSetNode()
        };

        DocumentNode document = new() { Definitions = [op, frag] };

        Assert.Equal(2, document.Definitions.Count);
        Assert.Same(op, document.Definitions[0]);
        Assert.Same(frag, document.Definitions[1]);
    }

    [Fact]
    public void OperationDefinitionNode_Defaults_AreAnonymousQueryWithEmptyCollections()
    {
        SelectionSetNode selectionSet = new();
        OperationDefinitionNode operation = new() { SelectionSet = selectionSet };

        Assert.Equal(OperationType.Query, operation.Operation);
        Assert.Null(operation.Name);
        Assert.Empty(operation.VariableDefinitions);
        Assert.Empty(operation.Directives);
        Assert.Same(selectionSet, operation.SelectionSet);
    }

    [Fact]
    public void OperationDefinitionNode_NamedMutationWithVariablesAndDirectives_PreservesAllMembers()
    {
        SourceLocation location = new(1, 1, 0, 40);
        VariableDefinitionNode variable = new()
        {
            Name = "input",
            Type = new NamedTypeNode { Name = "String" }
        };
        DirectiveNode directive = new() { Name = "auth" };
        SelectionSetNode selectionSet = new() { Selections = [new FieldNode { Name = "update" }] };

        OperationDefinitionNode operation = new()
        {
            Operation = OperationType.Mutation,
            Name = "UpdateUser",
            VariableDefinitions = [variable],
            Directives = [directive],
            SelectionSet = selectionSet,
            Location = location
        };

        IDefinitionNode definition = operation;
        Assert.Equal(OperationType.Mutation, operation.Operation);
        Assert.Equal("UpdateUser", operation.Name);
        Assert.Same(variable, Assert.Single(operation.VariableDefinitions));
        Assert.Same(directive, Assert.Single(operation.Directives));
        Assert.Same(selectionSet, operation.SelectionSet);
        Assert.Equal(location, definition.Location);
    }

    [Fact]
    public void FragmentDefinitionNode_DefaultsAndExplicitMembers_ArePreserved()
    {
        SourceLocation location = new(3, 1, 20, 60);
        NamedTypeNode typeCondition = new() { Name = "User" };
        DirectiveNode directive = new() { Name = "custom" };
        SelectionSetNode selectionSet = new() { Selections = [new FieldNode { Name = "id" }] };

        FragmentDefinitionNode minimal = new()
        {
            Name = "Minimal",
            TypeCondition = typeCondition,
            SelectionSet = selectionSet
        };
        FragmentDefinitionNode full = new()
        {
            Name = "Full",
            TypeCondition = typeCondition,
            Directives = [directive],
            SelectionSet = selectionSet,
            Location = location
        };

        IDefinitionNode fullDefinition = full;
        Assert.Equal("Minimal", minimal.Name);
        Assert.Empty(minimal.Directives);
        Assert.Equal("Full", full.Name);
        Assert.Same(typeCondition, full.TypeCondition);
        Assert.Same(directive, Assert.Single(full.Directives));
        Assert.Same(selectionSet, full.SelectionSet);
        Assert.Equal(location, fullDefinition.Location);
    }

    [Fact]
    public void SelectionSetNode_DefaultsAndHeterogeneousSelections_ArePreserved()
    {
        SelectionSetNode empty = new();
        Assert.Empty(empty.Selections);

        FieldNode field = new() { Name = "id" };
        FragmentSpreadNode spread = new() { Name = "UserFields" };
        InlineFragmentNode inline = new() { SelectionSet = new SelectionSetNode() };

        SelectionSetNode populated = new() { Selections = [field, spread, inline] };

        Assert.Equal(3, populated.Selections.Count);
        Assert.Same(field, populated.Selections[0]);
        Assert.Same(spread, populated.Selections[1]);
        Assert.Same(inline, populated.Selections[2]);
    }

    [Fact]
    public void FieldNode_Defaults_AreNullAndEmptyCollections()
    {
        FieldNode field = new() { Name = "email" };

        Assert.Null(field.Alias);
        Assert.Equal("email", field.Name);
        Assert.Empty(field.Arguments);
        Assert.Empty(field.Directives);
        Assert.Null(field.SelectionSet);
        Assert.Equal("email", field.ResponseKey);
    }

    [Theory]
    [InlineData(null, "user", "user")]
    [InlineData("admin", "user", "admin")]
    [InlineData("", "user", "")]
    public void FieldNode_ResponseKey_ReturnsAliasWhenNonNullOtherwiseName(
        string? alias,
        string name,
        string expectedResponseKey)
    {
        FieldNode field = new() { Alias = alias, Name = name };

        Assert.Equal(expectedResponseKey, field.ResponseKey);
    }

    [Fact]
    public void FieldNode_PopulatedCollectionsAndSelectionSet_ArePreserved()
    {
        ArgumentNode argument = new() { Name = "id", Value = new IntValueNode { Value = "1" } };
        DirectiveNode directive = new() { Name = "include" };
        SelectionSetNode nested = new() { Selections = [new FieldNode { Name = "name" }] };

        FieldNode field = new()
        {
            Alias = "primaryUser",
            Name = "user",
            Arguments = [argument],
            Directives = [directive],
            SelectionSet = nested
        };

        Assert.Equal("primaryUser", field.Alias);
        Assert.Equal("user", field.Name);
        Assert.Equal("primaryUser", field.ResponseKey);
        Assert.Same(argument, Assert.Single(field.Arguments));
        Assert.Same(directive, Assert.Single(field.Directives));
        Assert.Same(nested, field.SelectionSet);
    }

    [Fact]
    public void FragmentSpreadNode_DefaultsAndDirectives_ArePreserved()
    {
        DirectiveNode directive = new() { Name = "skip" };
        FragmentSpreadNode minimal = new() { Name = "Fields" };
        FragmentSpreadNode withDirective = new() { Name = "Fields", Directives = [directive] };

        Assert.Equal("Fields", minimal.Name);
        Assert.Empty(minimal.Directives);
        Assert.Same(directive, Assert.Single(withDirective.Directives));
    }

    [Fact]
    public void InlineFragmentNode_WithoutAndWithTypeCondition_ArePreserved()
    {
        SelectionSetNode selectionSet = new() { Selections = [new FieldNode { Name = "id" }] };
        NamedTypeNode typeCondition = new() { Name = "Article" };
        DirectiveNode directive = new() { Name = "include" };

        InlineFragmentNode untyped = new() { SelectionSet = selectionSet };
        InlineFragmentNode typed = new()
        {
            TypeCondition = typeCondition,
            Directives = [directive],
            SelectionSet = selectionSet
        };

        Assert.Null(untyped.TypeCondition);
        Assert.Empty(untyped.Directives);
        Assert.Same(selectionSet, untyped.SelectionSet);

        Assert.Same(typeCondition, typed.TypeCondition);
        Assert.Same(directive, Assert.Single(typed.Directives));
        Assert.Same(selectionSet, typed.SelectionSet);
    }

    [Fact]
    public void ISelectionNode_Projection_ExposesLocationAndDirectivesAcrossAllSelectionTypes()
    {
        SourceLocation fieldLoc = new(1, 1, 0, 2);
        SourceLocation spreadLoc = new(1, 4, 3, 8);
        SourceLocation inlineLoc = new(1, 10, 9, 20);
        DirectiveNode d1 = new() { Name = "d1" };
        DirectiveNode d2 = new() { Name = "d2" };
        DirectiveNode d3 = new() { Name = "d3" };

        ISelectionNode field = new FieldNode { Name = "id", Directives = [d1], Location = fieldLoc };
        ISelectionNode spread = new FragmentSpreadNode { Name = "F", Directives = [d2], Location = spreadLoc };
        ISelectionNode inline = new InlineFragmentNode
        {
            Directives = [d3],
            SelectionSet = new SelectionSetNode(),
            Location = inlineLoc
        };

        Assert.Equal(fieldLoc, field.Location);
        Assert.Same(d1, Assert.Single(field.Directives));

        Assert.Equal(spreadLoc, spread.Location);
        Assert.Same(d2, Assert.Single(spread.Directives));

        Assert.Equal(inlineLoc, inline.Location);
        Assert.Same(d3, Assert.Single(inline.Directives));
    }

    [Fact]
    public void ArgumentDirectiveAndVariableDefinitionNodes_DefaultsAndValues_ArePreserved()
    {
        IntValueNode argValue = new() { Value = "42" };
        ArgumentNode argument = new() { Name = "limit", Value = argValue };
        DirectiveNode emptyDirective = new() { Name = "deprecated" };
        DirectiveNode directiveWithArgs = new() { Name = "skip", Arguments = [argument] };

        NamedTypeNode varType = new() { Name = "Int" };
        VariableDefinitionNode minimalVar = new() { Name = "limit", Type = varType };
        VariableDefinitionNode fullVar = new()
        {
            Name = "limit",
            Type = varType,
            DefaultValue = argValue,
            Directives = [emptyDirective]
        };

        Assert.Equal("limit", argument.Name);
        Assert.Same(argValue, argument.Value);

        Assert.Equal("deprecated", emptyDirective.Name);
        Assert.Empty(emptyDirective.Arguments);
        Assert.Same(argument, Assert.Single(directiveWithArgs.Arguments));

        Assert.Equal("limit", minimalVar.Name);
        Assert.Same(varType, minimalVar.Type);
        Assert.Null(minimalVar.DefaultValue);
        Assert.Empty(minimalVar.Directives);

        Assert.Same(argValue, fullVar.DefaultValue);
        Assert.Same(emptyDirective, Assert.Single(fullVar.Directives));
    }

    [Fact]
    public void TypeNodes_NestedComposition_PreservesHierarchy()
    {
        NamedTypeNode named = new() { Name = "ID" };
        NonNullTypeNode innerNonNull = new() { InnerType = named };
        ListTypeNode list = new() { ElementType = innerNonNull };
        NonNullTypeNode outerNonNull = new() { InnerType = list };

        Assert.IsAssignableFrom<TypeNode>(named);
        Assert.IsAssignableFrom<TypeNode>(list);
        Assert.IsAssignableFrom<TypeNode>(outerNonNull);

        ListTypeNode unwrappedList = Assert.IsType<ListTypeNode>(outerNonNull.InnerType);
        NonNullTypeNode unwrappedItem = Assert.IsType<NonNullTypeNode>(unwrappedList.ElementType);
        NamedTypeNode unwrappedNamed = Assert.IsType<NamedTypeNode>(unwrappedItem.InnerType);
        Assert.Equal("ID", unwrappedNamed.Name);
    }

    [Fact]
    public void ValueNodes_AllNineVariantsAndObjectFieldNode_PreserveRawValuesAndStructure()
    {
        VariableNode variable = new() { Name = "id" };
        IntValueNode hugeInt = new() { Value = "99999999999999999999999" };
        FloatValueNode hugeFloat = new() { Value = "1e400" };
        StringValueNode str = new() { Value = "hello" };
        BooleanValueNode boolTrue = new() { Value = true };
        BooleanValueNode boolFalse = new() { Value = false };
        NullValueNode nullVal = new();
        EnumValueNode enumVal = new() { Value = "ACTIVE" };
        ListValueNode emptyList = new();
        ListValueNode populatedList = new() { Values = [variable, hugeInt, hugeFloat] };
        ObjectValueNode emptyObject = new();
        ObjectFieldNode objectField = new() { Name = "flag", Value = boolTrue };
        ObjectValueNode populatedObject = new() { Fields = [objectField] };

        Assert.IsAssignableFrom<ValueNode>(variable);
        Assert.Equal("id", variable.Name);
        Assert.Equal("99999999999999999999999", hugeInt.Value);
        Assert.Equal("1e400", hugeFloat.Value);
        Assert.Equal("hello", str.Value);
        Assert.True(boolTrue.Value);
        Assert.False(boolFalse.Value);
        Assert.IsAssignableFrom<ValueNode>(nullVal);
        Assert.Equal("ACTIVE", enumVal.Value);

        Assert.Empty(emptyList.Values);
        Assert.Equal(3, populatedList.Values.Count);
        Assert.Same(hugeInt, populatedList.Values[1]);

        Assert.Empty(emptyObject.Fields);
        Assert.IsAssignableFrom<ASTNode>(objectField);
        Assert.IsNotAssignableFrom<ValueNode>(objectField);
        Assert.Equal("flag", objectField.Name);
        Assert.Same(boolTrue, objectField.Value);
        Assert.Same(objectField, Assert.Single(populatedObject.Fields));
    }
}
