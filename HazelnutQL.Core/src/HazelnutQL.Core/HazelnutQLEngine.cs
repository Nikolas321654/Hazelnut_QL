using HazelnutQL.Core.Execution;
using HazelnutQL.Core.Validation;

namespace HazelnutQL.Core;

public class HazelnutQlEngine(
    ValidationEngine? validationEngine = null,
    ExecutionEngine? executionEngine = null)
    : GraphQLEngine(validationEngine, executionEngine);
