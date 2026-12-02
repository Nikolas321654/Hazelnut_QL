using HazelnutQL.Core.AST;
using HazelnutQL.Core.Schema;
using HazelnutQL.Core.Schema.Interfaces;

namespace HazelnutQL.Core.Execution;

public sealed record VariableCoercionResult(
    IReadOnlyDictionary<string, object?> Values,
    IReadOnlyList<GraphQLError> Errors)
{
    public bool HasErrors => Errors.Count > 0;
}

public class VariableCoercer
{
    public static VariableCoercionResult Coerce(
        Schema.Schema schema,
        OperationDefinitionNode operation,
        IReadOnlyDictionary<string, object?>? rawVariables)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(operation);

        Dictionary<string, object?> coerced = new(StringComparer.Ordinal);
        List<GraphQLError> errors = [];

        foreach (VariableDefinitionNode varDef in operation.VariableDefinitions)
        {
            IGraphQLType? targetType = schema.ResolveType(varDef.Type);
            if (targetType is null || !Schema.Schema.IsInputType(targetType))
            {
                errors.Add(new GraphQLError(
                    $"Variable '${varDef.Name}' has unknown or non-input type.",
                    [varDef.Location]));
                continue;
            }

            object? rawValue = null;
            bool hasValue = rawVariables is not null && rawVariables.TryGetValue(varDef.Name, out rawValue);
            if (!hasValue)
            {
                if (varDef.DefaultValue is not null)
                {
                    try
                    {
                        coerced[varDef.Name] = ValueCoercer.EvaluateAstValue(
                            varDef.DefaultValue,
                            targetType,
                            coerced,
                            $"${varDef.Name}");
                    }
                    catch (FormatException ex)
                    {
                        errors.Add(new GraphQLError(ex.Message, [varDef.DefaultValue.Location]));
                    }

                    continue;
                }

                if (targetType is NonNullType)
                {
                    errors.Add(new GraphQLError(
                        $"Variable '${varDef.Name}' of required type '{targetType.Name}' was not provided.",
                        [varDef.Location]));
                }

                continue;
            }

            try
            {
                coerced[varDef.Name] = ValueCoercer.CoerceRuntimeValue(targetType, rawValue, $"${varDef.Name}");
            }
            catch (FormatException ex)
            {
                errors.Add(new GraphQLError(ex.Message, [varDef.Location]));
            }
        }

        return new VariableCoercionResult(coerced, errors);
    }
}
