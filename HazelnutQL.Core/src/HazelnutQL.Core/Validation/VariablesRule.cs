using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Validation;

public class VariablesRule : IValidationRule
{
    public void Validate(ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        foreach (var op in context.Document.Definitions.OfType<OperationDefinitionNode>())
        {
            ValidateOperation(op, context);
        }
    }

    private static void ValidateOperation(OperationDefinitionNode op, ValidationContext context)
    {
        var declared = new Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)>(StringComparer.Ordinal);
        foreach (var varDef in op.VariableDefinitions)
        {
            var resolved = context.ResolveTypeNode(varDef.Type);
            if (!declared.TryAdd(varDef.Name, (varDef, resolved)))
            {
                context.ReportError($"There can be only one variable named '${varDef.Name}'.", varDef.Location);
            }
        }

        var usedVariables = new HashSet<string>(StringComparer.Ordinal);
        var visitedFragments = new HashSet<string>(StringComparer.Ordinal);
        var rootType = op.Operation == OperationType.Query ? context.Schema.Query : context.Schema.Mutation;

        CheckDirectives(op.Directives, declared, usedVariables, context);
        TraverseSelectionSet(op.SelectionSet, rootType, declared, usedVariables, visitedFragments, context);

        foreach (var (name, (node, _)) in declared)
        {
            if (!usedVariables.Contains(name))
            {
                context.ReportError($"Variable '${name}' is never used in operation.", node.Location);
            }
        }
    }

    private static void TraverseSelectionSet(
        SelectionSetNode selectionSet,
        IGraphQLType? parentType,
        Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> declared,
        HashSet<string> usedVariables,
        HashSet<string> visitedFragments,
        ValidationContext context)
    {
        var parentNamed = ValidationContext.Unwrap(parentType);

        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode field:
                    CheckDirectives(field.Directives, declared, usedVariables, context);
                    FieldDefinition? fieldDef = null;
                    if (parentNamed is ObjectType obj)
                    {
                        obj.Fields.TryGetValue(field.Name, out fieldDef);
                    }

                    foreach (var arg in field.Arguments)
                    {
                        IGraphQLType? expectedType = null;
                        if (fieldDef is not null && fieldDef.Arguments.TryGetValue(arg.Name, out var argDef))
                        {
                            expectedType = argDef.Type;
                        }

                        CheckValueVariables(arg.Value, expectedType, hasLocationDefault: false, declared, usedVariables, context);
                    }

                    if (field.SelectionSet is not null)
                    {
                        TraverseSelectionSet(field.SelectionSet, fieldDef?.Type, declared, usedVariables, visitedFragments, context);
                    }

                    break;

                case InlineFragmentNode inline:
                    CheckDirectives(inline.Directives, declared, usedVariables, context);
                    var inlineType = inline.TypeCondition is not null
                        ? context.Schema.GetType(inline.TypeCondition.Name)
                        : parentType;
                    TraverseSelectionSet(inline.SelectionSet, inlineType, declared, usedVariables, visitedFragments, context);
                    break;

                case FragmentSpreadNode spread:
                    CheckDirectives(spread.Directives, declared, usedVariables, context);
                    if (visitedFragments.Add(spread.Name) && context.Fragments.TryGetValue(spread.Name, out var frag))
                    {
                        var fragType = context.Schema.GetType(frag.TypeCondition.Name);
                        TraverseSelectionSet(frag.SelectionSet, fragType, declared, usedVariables, visitedFragments, context);
                    }

                    break;
            }
        }
    }

    private static void CheckDirectives(
        IReadOnlyList<DirectiveNode> directives,
        Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> declared,
        HashSet<string> usedVariables,
        ValidationContext context)
    {
        IGraphQLType boolNonNull = ScalarTypes.Boolean.NonNull();
        foreach (var directive in directives)
        {
            foreach (var arg in directive.Arguments)
            {
                IGraphQLType? expected = directive.Name is "skip" or "include" && arg.Name == "if"
                    ? boolNonNull
                    : null;
                CheckValueVariables(arg.Value, expected, hasLocationDefault: false, declared, usedVariables, context);
            }
        }
    }

    private static void CheckValueVariables(
        ValueNode value,
        IGraphQLType? expectedType,
        bool hasLocationDefault,
        Dictionary<string, (VariableDefinitionNode Node, IGraphQLType? Type)> declared,
        HashSet<string> usedVariables,
        ValidationContext context)
    {
        switch (value)
        {
            case VariableNode varNode:
                usedVariables.Add(varNode.Name);
                if (!declared.TryGetValue(varNode.Name, out var info))
                {
                    context.ReportError($"Variable '${varNode.Name}' is not defined.", varNode.Location);
                    return;
                }

                if (info.Type is not null && expectedType is not null)
                {
                    var hasDefault = info.Node.DefaultValue is not null || hasLocationDefault;
                    if (!IsVariableUsageAllowed(info.Type, hasDefault, expectedType))
                    {
                        context.ReportError(
                            $"Variable '${varNode.Name}' of type '{info.Type.Name}' used in position expecting type '{expectedType.Name}'.",
                            varNode.Location);
                    }
                }

                break;

            case ListValueNode list:
                var elemType = expectedType is NonNullType nn ? nn.InnerType : expectedType;
                if (elemType is ListType lt)
                {
                    elemType = lt.ElementType;
                }

                foreach (var item in list.Values)
                {
                    CheckValueVariables(item, elemType, hasLocationDefault: false, declared, usedVariables, context);
                }

                break;

            case ObjectValueNode obj:
                foreach (var field in obj.Fields)
                {
                    CheckValueVariables(field.Value, null, hasLocationDefault: false, declared, usedVariables, context);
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
