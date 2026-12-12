using System.Diagnostics.CodeAnalysis;
using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.TypeSystem;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Execution;

/// <summary>
/// Primary entry point for parsing, validating, coercing variables, and executing GraphQL operations.
/// </summary>
public class GraphQLEngine
{
    private readonly ValidationEngine _validationEngine;
    private readonly ExecutionEngine _executionEngine;
    private readonly ExecutionLimits _limits;

    /// <summary>
    /// Initializes a new <see cref="GraphQLEngine"/> instance.
    /// </summary>
    public GraphQLEngine(
        ValidationEngine? validationEngine = null,
        ExecutionLimits? limits = null)
        : this(validationEngine, ExecutionEngine.Default, limits)
    {
    }

    internal GraphQLEngine(
        ValidationEngine? validationEngine,
        ExecutionEngine? executionEngine,
        ExecutionLimits? limits = null)
    {
        _validationEngine = validationEngine ?? ValidationEngine.Default;
        _executionEngine = executionEngine ?? ExecutionEngine.Default;
        _limits = limits ?? ExecutionLimits.Default;
    }

    /// <summary>
    /// Parses, validates, coerces variables, and executes a GraphQL request.
    /// Syntax, validation, coercion, resource-limit, and user-code errors are returned in <see cref="ExecutionResult.Errors"/>;
    /// only cancellation of <paramref name="cancellationToken"/> (or null arguments) throws.
    /// </summary>
    public async Task<ExecutionResult> ExecuteAsync(
        Schema schema,
        string query,
        IReadOnlyDictionary<string, object?>? variables = null,
        string? operationName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        DocumentNode document;
        try
        {
            document = Parser.Parse(query, _limits.MaxTextDepth);
        }
        catch (GraphQLSyntaxException ex)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = [new GraphQLError(ex.Message, [ex.Location])]
            };
        }

        IReadOnlyList<GraphQLError> validationErrors = _validationEngine.Validate(schema, document, _limits);
        if (validationErrors.Count > 0)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = validationErrors
            };
        }

        if (!TrySelectOperation(document, operationName, out OperationDefinitionNode? operation, out GraphQLError? opError))
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = [opError]
            };
        }

        VariableCoercionResult coercionResult = VariableCoercer.Coerce(schema, operation, variables, _limits);
        if (coercionResult.HasErrors)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = coercionResult.Errors
            };
        }

        return await _executionEngine.ExecuteAsync(
            schema,
            document,
            operation,
            coercionResult.Values,
            _limits,
            cancellationToken).ConfigureAwait(false);
    }

    private static bool TrySelectOperation(
        DocumentNode document,
        string? operationName,
        [NotNullWhen(true)] out OperationDefinitionNode? operation,
        [NotNullWhen(false)] out GraphQLError? error)
    {
        List<OperationDefinitionNode> operations = [];
        foreach (IDefinitionNode definition in document.Definitions)
        {
            if (definition is OperationDefinitionNode op)
            {
                operations.Add(op);
            }
        }

        if (string.IsNullOrEmpty(operationName))
        {
            if (operations.Count == 1)
            {
                operation = operations[0];
                error = null;
                return true;
            }

            operation = null;
            error = new GraphQLError("Must provide operation name if query contains multiple operations.", [document.Location]);
            return false;
        }

        foreach (OperationDefinitionNode op in operations)
        {
            if (string.Equals(op.Name, operationName, StringComparison.Ordinal))
            {
                operation = op;
                error = null;
                return true;
            }
        }

        operation = null;
        error = new GraphQLError($"Unknown operation named '{operationName}'.", [document.Location]);
        return false;
    }
}
