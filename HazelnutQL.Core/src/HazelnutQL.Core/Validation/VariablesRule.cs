using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Validation;

public class VariablesRule : IValidationRule
{
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        HashSet<string> globallyVisitedFragments = new(StringComparer.Ordinal);

        foreach (IDefinitionNode def in context.Document.Definitions)
        {
            if (context.ShouldAbortValidation)
            {
                return;
            }

            if (def is OperationDefinitionNode op)
            {
                ValidateOperation(op, context, globallyVisitedFragments);
            }
        }

        if (!context.ShouldAbortValidation && globallyVisitedFragments.Count < context.Fragments.Count)
        {
            Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> emptyDeclared =
                new(StringComparer.Ordinal);
            HashSet<string> unusedVars = new(StringComparer.Ordinal);

            foreach (FragmentDefinitionNode frag in context.Fragments.Values)
            {
                if (context.ShouldAbortValidation)
                {
                    return;
                }

                if (!globallyVisitedFragments.Add(frag.Name))
                {
                    continue;
                }

                CheckDirectives(frag.Directives, emptyDeclared, unusedVars, context, 0);
                if (context.ShouldAbortValidation)
                {
                    return;
                }

                IGraphQLType? fragType = context.Schema.GetType(frag.TypeCondition.Name);
                TraverseSelectionSet(
                    frag.SelectionSet,
                    fragType,
                    emptyDeclared,
                    unusedVars,
                    globallyVisitedFragments,
                    context);
            }
        }
    }

    private static void ValidateOperation(
        OperationDefinitionNode op,
        ValidationContext context,
        HashSet<string> globallyVisitedFragments)
    {
        Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> declared =
            new(StringComparer.Ordinal);
        foreach (VariableDefinitionNode varDef in op.VariableDefinitions)
        {
            IGraphQLType? resolved = context.ResolveTypeNode(varDef.Type);
            if (!declared.TryAdd(varDef.Name, (varDef, resolved)))
            {
                context.ReportError($"There can be only one variable named '${varDef.Name}'.", varDef.Location);
            }
        }

        HashSet<string> usedVariables = new(StringComparer.Ordinal);
        HashSet<string> visitedFragments = new(StringComparer.Ordinal);
        ObjectType? rootType = op.Operation == OperationType.Query ? context.Schema.Query : context.Schema.Mutation;

        foreach (VariableDefinitionNode varDef in op.VariableDefinitions)
        {
            if (context.ShouldAbortValidation)
            {
                return;
            }

            CheckDirectives(varDef.Directives, declared, usedVariables, context, 0);
        }

        if (context.ShouldAbortValidation)
        {
            return;
        }

        CheckDirectives(op.Directives, declared, usedVariables, context, 0);
        if (context.ShouldAbortValidation)
        {
            return;
        }

        TraverseSelectionSet(op.SelectionSet, rootType, declared, usedVariables, visitedFragments, context);
        if (context.ShouldAbortValidation)
        {
            return;
        }

        foreach (string fragName in visitedFragments)
        {
            globallyVisitedFragments.Add(fragName);
        }

        foreach ((string name, (VariableDefinitionNode node, IGraphQLType? _)) in declared)
        {
            if (!usedVariables.Contains(name))
            {
                context.ReportError($"Variable '${name}' is never used in operation.", node.Location);
            }
        }
    }

    private static void TraverseSelectionSet(
        SelectionSetNode rootSelectionSet,
        IGraphQLType? rootParentType,
        Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> declared,
        HashSet<string> usedVariables,
        HashSet<string> visitedFragments,
        ValidationContext context)
    {
        Stack<(SelectionSetNode Set, IGraphQLType? ParentType)> stack = new();
        stack.Push((rootSelectionSet, rootParentType));

        while (stack.Count > 0 && !context.ShouldAbortValidation)
        {
            (SelectionSetNode selectionSet, IGraphQLType? parentType) = stack.Pop();
            IGraphQLType? parentNamed = ValidationContext.Unwrap(parentType);

            foreach (ISelectionNode selection in selectionSet.Selections)
            {
                if (context.ShouldAbortValidation)
                {
                    return;
                }

                switch (selection)
                {
                    case FieldNode field:
                        CheckDirectives(field.Directives, declared, usedVariables, context, 0);
                        if (context.ShouldAbortValidation)
                        {
                            return;
                        }

                        FieldDefinition? fieldDef = null;
                        if (parentNamed is ObjectType obj)
                        {
                            obj.Fields.TryGetValue(field.Name, out fieldDef);
                        }

                        foreach (ArgumentNode arg in field.Arguments)
                        {
                            if (context.ShouldAbortValidation)
                            {
                                return;
                            }

                            IGraphQLType? expectedType = null;
                            bool hasLocationDefault = false;
                            if (fieldDef is not null && fieldDef.Arguments.TryGetValue(arg.Name, out ArgumentDefinition? argDef))
                            {
                                expectedType = argDef.Type;
                                hasLocationDefault = argDef.HasDefaultValue && argDef.DefaultValue is not null;
                            }

                            CheckValueVariables(arg.Value, expectedType, hasLocationDefault, declared, usedVariables, context, 0);
                        }

                        if (field.SelectionSet is not null)
                        {
                            stack.Push((field.SelectionSet, fieldDef?.Type));
                        }

                        break;

                    case InlineFragmentNode inline:
                        CheckDirectives(inline.Directives, declared, usedVariables, context, 0);
                        IGraphQLType? inlineType = inline.TypeCondition is not null
                            ? context.Schema.GetType(inline.TypeCondition.Name)
                            : parentType;
                        stack.Push((inline.SelectionSet, inlineType));
                        break;

                    case FragmentSpreadNode spread:
                        CheckDirectives(spread.Directives, declared, usedVariables, context, 0);
                        if (visitedFragments.Add(spread.Name) && context.Fragments.TryGetValue(spread.Name, out FragmentDefinitionNode? frag))
                        {
                            CheckDirectives(frag.Directives, declared, usedVariables, context, 0);
                            IGraphQLType? fragType = context.Schema.GetType(frag.TypeCondition.Name);
                            stack.Push((frag.SelectionSet, fragType));
                        }

                        break;
                }
            }
        }
    }

    private static void CheckDirectives(
        IReadOnlyList<DirectiveNode> directives,
        Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> declared,
        HashSet<string> usedVariables,
        ValidationContext context,
        int depth)
    {
        foreach (DirectiveNode directive in directives)
        {
            foreach (ArgumentNode arg in directive.Arguments)
            {
                if (context.ShouldAbortValidation)
                {
                    return;
                }

                IGraphQLType? expected = BuiltInDirectives.GetArgumentType(directive.Name, arg.Name);
                CheckValueVariables(arg.Value, expected, hasLocationDefault: false, declared, usedVariables, context, depth);
            }
        }
    }

    private static void CheckValueVariables(
        ValueNode value,
        IGraphQLType? expectedType,
        bool hasLocationDefault,
        Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> declared,
        HashSet<string> usedVariables,
        ValidationContext context,
        int depth)
    {
        if (context.ShouldAbortValidation)
        {
            return;
        }

        if (depth > context.Limits.MaxValueDepth)
        {
            context.ReportError($"Value exceeds maximum nesting depth of {context.Limits.MaxValueDepth}.", value.Location);
            context.AbortValidation();
            return;
        }

        switch (value)
        {
            case VariableNode varNode:
                usedVariables.Add(varNode.Name);
                if (!declared.TryGetValue(varNode.Name, out (VariableDefinitionNode Node, IGraphQLType? Type) info))
                {
                    context.ReportError($"Variable '${varNode.Name}' is not defined.", varNode.Location);
                    return;
                }

                if (info.Type is not null && expectedType is not null)
                {
                    bool hasNonNullVarDefault = info.Node.DefaultValue is not null and not NullValueNode;
                    bool hasDefault = hasNonNullVarDefault || hasLocationDefault;
                    if (!IsVariableUsageAllowed(info.Type, hasDefault, expectedType))
                    {
                        context.ReportError(
                            $"Variable '${varNode.Name}' of type '{info.Type.Name}' used in position expecting type '{expectedType.Name}'.",
                            varNode.Location);
                    }
                }

                break;

            case ListValueNode list:
                IGraphQLType? unwrapped = expectedType is NonNullType nn ? nn.InnerType : expectedType;
                IGraphQLType? elemType = unwrapped is ListType lt ? lt.ElementType : null;

                foreach (ValueNode item in list.Values)
                {
                    if (context.ShouldAbortValidation)
                    {
                        return;
                    }

                    CheckValueVariables(item, elemType, hasLocationDefault: false, declared, usedVariables, context, depth + 1);
                }

                break;

            case ObjectValueNode obj:
                foreach (ObjectFieldNode field in obj.Fields)
                {
                    if (context.ShouldAbortValidation)
                    {
                        return;
                    }

                    CheckValueVariables(field.Value, null, hasLocationDefault: false, declared, usedVariables, context, depth + 1);
                }

                break;
        }
    }

    private static bool IsVariableUsageAllowed(IGraphQLType variableType, bool hasDefaultValue, IGraphQLType locationType)
    {
        if (locationType is NonNullType locNonNull && variableType is not NonNullType)
        {
            if (!hasDefaultValue)
            {
                return false;
            }

            return AreTypesCompatible(variableType, locNonNull.InnerType);
        }

        return AreTypesCompatible(variableType, locationType);
    }

    private static bool AreTypesCompatible(IGraphQLType variableType, IGraphQLType locationType)
    {
        if (locationType is NonNullType locNn)
        {
            if (variableType is not NonNullType varNn)
            {
                return false;
            }

            return AreTypesCompatible(varNn.InnerType, locNn.InnerType);
        }

        if (variableType is NonNullType nn)
        {
            return AreTypesCompatible(nn.InnerType, locationType);
        }

        if (locationType is ListType locList)
        {
            return variableType is ListType varList && AreTypesCompatible(varList.ElementType, locList.ElementType);
        }

        if (variableType is ListType)
        {
            return false;
        }

        return ReferenceEquals(variableType, locationType) || variableType.Name == locationType.Name;
    }
}
