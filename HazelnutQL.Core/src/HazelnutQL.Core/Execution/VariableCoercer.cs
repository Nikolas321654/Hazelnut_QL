using HazelnutQL.Core.AST;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.TypeSystem.Interfaces;

namespace HazelnutQL.Core.Execution;

public sealed record VariableCoercionResult(
    CoercedVariables Values,
    IReadOnlyList<GraphQLError> Errors)
{
    public bool HasErrors => Errors.Count > 0;
}

public class VariableCoercer
{
    public static VariableCoercionResult Coerce(
        Schema schema,
        OperationDefinitionNode operation,
        IReadOnlyDictionary<string, object?>? rawVariables,
        ExecutionLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(operation);

        ExecutionLimits effectiveLimits = limits ?? ExecutionLimits.Default;
        Dictionary<string, object?> coerced = new(StringComparer.Ordinal);
        CoercedVariables coercedVariables = new(coerced);
        List<GraphQLError> errors = [];

        foreach (VariableDefinitionNode varDef in operation.VariableDefinitions)
        {
            IGraphQLType? targetType = schema.ResolveType(varDef.Type, effectiveLimits.MaxTypeDepth);
            if (targetType is null || !Schema.IsInputType(targetType))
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
                            coercedVariables,
                            $"${varDef.Name}",
                            effectiveLimits.MaxValueDepth);
                    }
                    catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
                    {
                        errors.Add(new GraphQLError(ExecutionErrorHelper.NormalizeErrorMessage(ex), [varDef.DefaultValue.Location]));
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
                coerced[varDef.Name] = ValueCoercer.CoerceRuntimeValue(
                    targetType,
                    rawValue,
                    $"${varDef.Name}",
                    effectiveLimits.MaxValueDepth);
            }
            catch (Exception ex) when (!ExecutionErrorHelper.IsFatal(ex))
            {
                errors.Add(new GraphQLError(ExecutionErrorHelper.NormalizeErrorMessage(ex), [varDef.Location]));
            }
        }

        return new VariableCoercionResult(coercedVariables, errors);
    }
}
