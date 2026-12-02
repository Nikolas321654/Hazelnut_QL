using HazelnutQL.Core.AST;
using HazelnutQL.Core.AST.Interfaces;
using HazelnutQL.Core.Parsing;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core.Execution;

public class GraphQLEngine
{
    private readonly ValidationEngine _validationEngine;
    private readonly ExecutionEngine _executionEngine;

    public GraphQLEngine(
        ValidationEngine? validationEngine = null,
        ExecutionEngine? executionEngine = null)
    {
        _validationEngine = validationEngine ?? ValidationEngine.Default;
        _executionEngine = executionEngine ?? ExecutionEngine.Default;
    }

    public async Task<ExecutionResult> ExecuteAsync(
        Schema.Schema schema,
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
            document = Parser.Parse(query);
        }
        catch (GraphQLSyntaxException ex)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = [new GraphQLError(ex.Message, [ex.Location])]
            };
        }

        IReadOnlyList<GraphQLError> validationErrors = _validationEngine.Validate(schema, document);
        if (validationErrors.Count > 0)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = validationErrors
            };
        }

        (OperationDefinitionNode? operation, GraphQLError? opError) = SelectOperation(document, operationName);
        if (opError is not null || operation is null)
        {
            return new ExecutionResult
            {
                Data = null,
                Errors = [opError!]
            };
        }

        VariableCoercionResult coercionResult = VariableCoercer.Coerce(schema, operation, variables);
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
            cancellationToken).ConfigureAwait(false);
    }

    private static (OperationDefinitionNode? Operation, GraphQLError? Error) SelectOperation(
        DocumentNode document,
        string? operationName)
    {
        List<OperationDefinitionNode> operations = [];
        foreach (IDefinitionNode definition in document.Definitions)
        {
            if (definition is OperationDefinitionNode op)
            {
                operations.Add(op);
            }
        }

        if (operations.Count == 0)
        {
            return (null, new GraphQLError("Document does not contain any operations.", [document.Location]));
        }

        if (string.IsNullOrEmpty(operationName))
        {
            if (operations.Count == 1)
            {
                return (operations[0], null);
            }

            return (null, new GraphQLError("Must provide operation name if query contains multiple operations.", [document.Location]));
        }

        OperationDefinitionNode? matching = null;
        foreach (OperationDefinitionNode op in operations)
        {
            if (string.Equals(op.Name, operationName, StringComparison.Ordinal))
            {
                matching = op;
                break;
            }
        }

        if (matching is null)
        {
            return (null, new GraphQLError($"Unknown operation named '{operationName}'.", [document.Location]));
        }

        return (matching, null);
    }
}
