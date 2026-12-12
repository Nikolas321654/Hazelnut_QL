# DESIGN DOCUMENT - Hazelnut_QL

**Project:** Custom GraphQL Execution Engine

**Specification baseline:** [GraphQL Specification, September 2025 edition](https://spec.graphql.org/September2025/). Every lexical, syntactic, validation and execution rule in this document refers to that edition unless a deviation is listed in section 2.5. The specification behavioural reference is graphql-js 16, complemented in `HazelnutQL.Core.Tests` by automated differential lexer/parser oracle properties against `HotChocolate.Language` (test-project only; `HazelnutQL.Core` itself has zero external dependencies).

## 1. General Overview and System Goals

* **Purpose:** A standalone algorithmic class library for lexical analysis, syntactic parsing, static validation, and asynchronous execution of GraphQL queries without dependencies on databases, HTTP, or third-party frameworks.
* **Inputs:** GraphQL query string (`document string`), schema graph (`Schema`), variables dictionary (`variables`).
* **Outputs:** Execution result (`ExecutionResult`), containing a results dictionary (`data`) and/or a list of errors (`errors`), complying with the GraphQL specification edition named above and with the selection tree.
* **Main Entry Point:** `GraphQLEngine` — a Facade class encapsulating `Parser` (and its `Lexer`), `ValidationEngine`, `VariableCoercer`, and `ExecutionEngine`, parameterized by `ExecutionLimits`. The end consumer interacts with only a few core types in `HazelnutQL.Core.TypeSystem` and `HazelnutQL.Core.Execution` to build the schema and trigger execution.

## 2. Functional Requirements

### 2.1. Lexical and Syntactic Analysis (Compiler Frontend)

1. **Tokenization (Lexer):**
   * Recognition of punctuation marks (`{`, `}`, `(`, `)`, `:`, `$`, `@`, `...`, `!`, `[`, `]`, etc.).
   * Recognition of keywords (`query`, `mutation`).
   * Recognition of literals: strings (`"..."` and block strings `"""..."""`), integers (`Int`), floating-point numbers (`Float`), boolean values (`true`/`false`), `null`.
   * String escapes: `\uXXXX` (including surrogate pairs) and braced `\u{...}` escapes for any Unicode scalar value; lone surrogates (escaped or raw) are rejected.
   * Source characters (September 2025): every Unicode scalar value is accepted inside strings, including raw control characters; raw lone surrogates are rejected.
   * Tracking exact character coordinates (line, column) for generating error messages. CR LF, CR and LF each terminate one line.
   * Ignoring comments (`# ...`), whitespace, commas, and the byte-order mark.

2. **AST Construction (Parser):**
   * Building a typed Abstract Syntax Tree (AST).
   * Support for operations (`query`, `mutation`).
   * Support for fields (`Field`), nested selections (`SelectionSet`), aliases (`Alias`), and arguments (`Arguments`).
   * Support for fragments: named fragments (`FragmentDefinition`) and inline fragments (`Inline Fragment`).
   * Support for variable declarations (`VariableDefinitions`), including default values (constant values only) and constant directives (`VariableDefinition : Variable : Type DefaultValue? Directives[Const]?`).
   * Support for directives (`@skip`, `@include`).
   * Numeric literals are kept as their source lexeme in the AST (`IntValueNode.Value`, `FloatValueNode.Value`); range and representability are checked during value coercion, not by the parser.
   * Nesting-depth guard: selection sets, list types, list values and object values share one depth counter (default limit 64, configurable via `Parser.Parse(source, maxDepth)`, which must be positive). Exceeding it is a syntax error, not a stack overflow.
    
### 2.2. Type System and Schema Builder (Reflection-Free)

1. **Built-in Scalar Types:** `Int`, `Float`, `String`, `Boolean`, `ID`.
2. **Type Modifiers (Wrapper Types):**
   * `NonNullType` (guarantees non-null values).
   * `ListType` (lists/arrays).
3. **Complex and Polymorphic Types:**
   * `ObjectType` (hierarchical structures with a set of typed fields and arguments).
   * `UnionType` (a union of multiple object types with a concrete type resolution function `ResolveType`).
4. **Configurator (Fluent API):**
   * Declarative syntax for describing the schema in code.
   * Explicit assignment of resolver delegates (`ctx => ...`) to each field without "magical" class scanning via reflection.
   * A field without a resolver uses the default resolver: if the parent value is an `IReadOnlyDictionary<string, object?>`, `IDictionary<string, object?>`, or a `JsonElement` with `ValueKind == JsonValueKind.Object`, the value stored under the field name is returned; otherwise the field resolves to `null`. No reflection is used.
   * Argument defaults are expressed by constructor choice: `ArgumentDefinition(name, type)` has no default; `ArgumentDefinition(name, type, defaultValue)` has a default (which may be `null`).
5. **Schema freezing & validation:** constructing a `Schema` registers every reachable type, checks name uniqueness (including clashes with built-in scalars), input types for arguments (`Schema.IsInputType` accepts only built-in/custom `ScalarType`s and wrappers over them; `IInputType` cannot be implemented outside the assembly), validates every `ArgumentDefinition.DefaultValue` against its `Type` via input coercion, checks non-empty unions, and then freezes the registered `ObjectType`s and `UnionType`s. Adding fields or union members afterwards throws `InvalidOperationException`.

### 2.3. Algorithmic Validation (Validation Engine)

All validation rules from the GraphQL September 2025 specification (section 5) applicable to the supported type system are enforced by `ValidationEngine` before any resolver is invoked:

1. **Operation Checks (`OperationDefinitionsRule`, `KnownTypeNamesRule`):**
   * Document contains at least one operation.
   * *Operation Type Existence*: `mutation` requires a configured `Mutation` root type.
   * *Operation Name Uniqueness* and *Lone Anonymous Operation*.
2. **Field & Selection Merging Checks (`LeafFieldSelectionsRule`, `OverlappingFieldsCanBeMergedRule`):**
   * *Field Selections* exist on the parent `ObjectType` (and are not queried directly on a `UnionType`).
   * *Leaf Field Selections*: scalar fields cannot have selection sets; object and union fields must have selection sets.
   * *Field Selection Merging* (*OverlappingFieldsCanBeMergedRule*): fields sharing a response key must have compatible response shapes; when parent types can overlap, field names and arguments must match as well. Nested selections preserve mutual-exclusivity context and cache by `(SelectionSet, MutualExclusivity)`. Work is bounded by `ExecutionLimits.MaxValidationWork` (default `500,000`).
3. **Argument Checks (`LeafFieldSelectionsRule`, `KnownTypeNamesRule`):**
   * *Argument Names*, *Argument Uniqueness*, and *Required Arguments* on both fields and directives (`@skip(if:)`, `@include(if:)`).
4. **Fragment Checks (`NoFragmentCyclesRule`, `NoUnusedFragmentsRule`, `KnownTypeNamesRule`):**
   * *Fragment Name Uniqueness* and *Fragments Must Be Used* (`NoUnusedFragmentsRule`).
   * *Fragment Spread Type Existence*, *Fragments on Composite Types* (fragments cannot target scalars), *Fragment Spread Target Defined*, and *Fragment Spread Is Possible* (type compatibility via shared `TypeCompatibility`).
   * *No Fragment Cycles*: iterative 3-color DFS detecting mutual and recursive fragment spreads before expansion.
5. **Value & Directive Checks (`ValuesOfCorrectTypeRule`, `KnownTypeNamesRule`):**
   * *Values of Correct Type*: validates literals, lists (including single-value-to-list coercion), non-nulls, and rejects object literals where unsupported; catches any non-fatal exception from custom scalar `ParseLiteral` as a validation error.
   * *Directives Are Defined*, *Directives Are in Valid Locations*, and *Directives Are Unique per Location*.
6. **Variable Checks (`VariablesRule`):**
   * *Variable Uniqueness*, *Variables Are Input Types*, *All Variable Uses Defined*, *All Variables Used* (per operation, including across shared fragments), and *All Variable Usages Are Allowed* (including list/non-null compatibility and directive `if:` arguments).
7. **Expanded Depth Check (`ExpandedDepthValidator`):**
   * Runs upfront after cycle detection and before rules that traverse expanded selections, using the same depth unit as execution (`path` depth including schema list wrappers + spread depth in the current selection set, bounded by `ExecutionLimits.MaxExpandedDepth = 256`). Uses bottom-up DAG dynamic programming to compute per-selection-set `(ImmediateSpreadDelta, PathSubtreeDelta)` summaries in linear $O(V + E)$ time (preventing exponential re-traversal on diamond fragment graphs and guaranteeing exact soundness across mixed spread/path reuse), with a bounded single-path descent to report the first violating `SourceLocation`. Exceeding any limit aborts further validation with a single located error.

### 2.4. Execution Core (Execution Engine)

1. **Variable Preparation (Coercion):** Validation of the external JSON variables dictionary, type checking, and applying default values.
2. **Operation Execution:**
   * `Query`: asynchronous parallel execution of root-level fields.
   * `Mutation`: strict sequential execution of top-level fields to prevent race conditions.
3. **Selection Merging:** Merging identical fields and fragments at the same level into a single result.
4. **Directive Processing:** Evaluating `@include(if: ...)` and `@skip(if: ...)` directives before executing a node.
5. **Null Bubbling (Bubble-up Nullability):** If a field typed as `NonNull` returns `null` or throws an exception, `null` bubbles up to the nearest parent field that allows nullable values.

### 2.5. Scope, Design Decisions, and Known Deviations from the September 2025 Edition

* **Out of scope:** subscriptions, type-system definitions and extensions (SDL), interfaces, input object types, enum types, introspection (including `__typename`).
* **Not yet supported:** descriptions on executable definitions (a string before an operation, fragment or variable definition) are rejected by the parser.
* **Unified Resource Limits (`ExecutionLimits`):**
  * `MaxTextDepth` (default `64`): syntactic nesting in `Parser` (selection sets, list types, list values, object values).
  * `MaxTypeDepth` (default `64`): list-wrapper nesting in `Schema.ResolveType` (aligned with `Parser`, where `NonNull` does not consume depth).
  * `MaxExpandedDepth` (default `256`): expanded selection depth (`path` depth including schema `ListType` wrappers + fragment spread depth in the current selection set), checked upfront in validation and defended in `FieldCollector`.
  * `MaxValueDepth` (default `128`): input value nesting in `ValuesOfCorrectTypeRule`, `VariablesRule`, and `ValueCoercer`.
  * `MaxValidationWork` (default `500,000`): complexity budget in `OverlappingFieldsCanBeMergedRule`.
  * Every limit violation produces a located `GraphQLError` in `ExecutionResult.Errors` and never throws an unhandled exception.
* **User-Code Error & Cancellation Semantics:**
  * Every non-fatal exception from user code (resolvers, `UnionType.ResolveType`, list enumerators, custom `ScalarType` `ParseValue`/`ParseLiteral`/`Serialize`), including exceptions with empty/whitespace messages or `TaskCanceledException` timeouts when the request's own `CancellationToken` is not cancelled, is captured as a `GraphQLError` in `ExecutionResult`. Only cancellation of the request's `CancellationToken` aborts execution with `OperationCanceledException`.
* **Scalar Coercion Decisions:**
  * `Int` input coercion rejects string values such as `"123"` and rejects JSON floating-point numbers such as `1.0` or `1e3`, matching `ID` input coercion under Spec 2025 §3.5.5.
  * Output coercion for `Int` is strict (e.g., `"7"` raises an execution error, allowed by Spec 2025 §3.5.1).
* **Execution Ordering & Determinism:**
  * Sibling fields below the root run concurrently (inside mutations as well, per Spec 2025 §6.3.3/§6.3.4).
  * Both `data` key order and `errors` order are deterministic: parallel branches collect errors locally and merge them in field selection order after `Task.WhenAll`.
* **Error positions (convention):** an unterminated string is reported at its opening quote, and a malformed number at its first character (graphql-js reports the character where scanning stopped).

## 3. How It Works (Internal Processing Pipeline)

The lifecycle of each query consists of 5 sequential steps where data flows strictly in one direction (this is the order implemented by `GraphQLEngine.ExecuteAsync`):

```mermaid
graph TD
    A[Query Document] --> B[1. Lexer]
    B --> C[Tokens]
    C --> D[2. Parser]
    D --> E[AST]
    E --> H["3. Validator (Visitor)"]
    H -- "(If validation succeeds)" --> G[4. Variable Coercion]
    F[Variables Dictionary] --> G
    G -- "(If coercion succeeds)" --> I[5. Execution Engine]
    J[Schema + Resolvers] --> I
    I --> K["ExecutionResult (JSON)"]
```

### Step 1: Lexical Analysis (Lexer)
* **Algorithm:** Single-pass Finite State Machine (FSM).
* **Operation:**
  * Reads the input string character by character.
  * Discards insignificant characters (whitespace, commas, line breaks).
  * Determines the token type based on the first character (e.g., `"` starts reading a string, a digit or `-` starts a number, a letter starts an identifier or keyword).
  * Outputs a sequence of `Token` objects.

### Step 2: Syntactic Analysis (Parser)
* **Algorithm:** Recursive Descent Parsing with 1-token lookahead.
* **Operation:**
  * The `ParseDocument()` method calls `ParseDefinition()`, which determines the node type (operation or fragment) based on keywords.
  * Selectors are then parsed recursively: `ParseSelectionSet()` $\rightarrow$ `ParseField()` $\rightarrow$ `ParseArguments()`.
  * Forms a hierarchical tree of acyclic AST (*Abstract Syntax Tree*) objects with `DocumentNode` as the root.

### Step 3: Static Validation (Validation Engine)
* **Algorithm:** Visitor pattern with Depth-First Search (DFS).
* **Operation:**
  * The validator traverses the AST alongside the schema types.
  * A chain of validation rules (*Rule Set*) is applied to each node.
  * **Fragment Cycle Detection:** A directed graph of fragment spreads `Fragment A -> Fragment B` is constructed. A DFS algorithm with three-color vertex marking (*White* — unvisited, *Gray* — currently on the recursion stack, *Black* — completely processed) is applied. If the algorithm encounters a "gray" vertex, a cycle is detected, and a validation error is generated. Cycle detection runs before any fragment is expanded.
  * The AST walk is bounded (depth 256); deeper documents produce a validation error instead of unbounded recursion.
  * If at least one error is found, query execution is halted before any resolvers are invoked (protecting the system from unnecessary load).

### Step 4: Variable Coercion
* **Operation:**
  * After validation succeeds and the operation is selected, `VariableCoercer.Coerce` compares the external JSON variables dictionary against the declared variables (`VariableDefinitions`) and produces a `CoercedVariables` wrapper (preventing double coercion of custom scalars at field/directive use sites).
  * Checks type compatibility using the scalar's input coercion (`ScalarType.ParseValue`), e.g. whether `123` can be coerced to the `Int` scalar.
  * If a required variable (`NonNull`) is missing, an error is generated; if an optional variable is missing but has a default value, the default value is substituted.
  * Built-in scalars use separate functions for input coercion (`ParseValue`) and result coercion (`Serialize`). Input coercion is strict; result coercion may convert without loss (e.g. `String` serializes an `Int`).

### Step 5: Query Execution (Execution Engine)
* **Algorithm:** Recursive asynchronous evaluation of the selection tree (*Selection Set Execution*).
* **Operation:**
  1. **Root Level:**
     * If `Query`: all top-level fields are resolved in parallel (`Task.WhenAll`).
     * If `Mutation`: root fields are resolved strictly sequentially using `await`.
  2. **Field Evaluation:**
     * Fields are grouped by response key by `FieldCollector.CollectFields` (the spec's *CollectFields* algorithm): `@skip` / `@include` are evaluated, fragment type conditions are applied, and overlapping selections are merged. If the condition dictates skipping, the field is ignored entirely.
     * `CollectFields` measures depth on the **expanded** selection tree (response path length plus fragment nesting) and rejects anything deeper than 256, so composed fragments cannot drive the recursive executor into a stack overflow.
     * The resolver bound in the schema is invoked: `resolver(fieldExecutionContext)`; fields without a resolver use the default resolver described in section 2.2.
     * The returned raw data becomes the `Source` for nested selections.
  3. **Result Type Handling:**
     * **Scalar:** written to the final dictionary under the field's name (or its alias).
     * **Object:** execution of its child `SelectionSet` is invoked recursively.
     * **List:** subfields are resolved recursively for each item in the list, forming the final array.
     * **Union:** the concrete `ObjectType` is determined via `ResolveType(source)`, after which inline fragments are filtered for that specific type.
  4. **Null Bubbling Rule (Bubble-up):**
     * If a resolver for a field marked as `NonNull` returns `null` or throws an exception, an error is added to the `errors` list, and the field's value is forced to `null`.
     * Because it is `NonNull`, it invalidates the parent object: the parent object is replaced with `null`.
     * This process recursively "bubbles up" until it reaches a field that allows nullable values (or, in the worst case, the entire `data` block becomes `null`).

## 4. Testing Strategy

Since the project is a pure algorithmic core, quality is guaranteed through three testing tiers and comprehensive End-to-End scenarios:

1. **Unit & Whole-Result Integration Testing:** Isolated checks for each class and whole-result JSON + error-location/path assertions (`ExecutionTestAssertions`, `ValidationTestAssertions`):
   * Lexer tests for edge cases (unterminated strings, unexpected EOF, Unicode & surrogate boundaries).
   * Parser tests for accurate AST node construction and span invariants.
   * Schema & scalar coercion tests (all 17 validation rules, invalid schema defaults, `IInputType` sealing, literal messages).
   * Query execution tests verifying `null` bubbling, `JsonElement` objects, dictionary rejection for lists, user-code fault matrix (resolvers, `ResolveType`, `Serialize`, list enumerators, timeouts vs request cancellation), and `ConfigureAwait(false)` safety under a single-threaded `SynchronizationContext`.

2. **Property-Based Testing** (using *FsCheck* with full 32-bit `DoNotSize<int>` seeds and `Prop.Classify`):
   * Generation of nested queries with random depth, aliases, lists, and `@skip`/`@include` directives over a recursive schema, comparing the serialized JSON output against a full ground-truth model.
   * Null-bubbling property covering nullable and non-null parents, siblings, and aliases with exact error path verification.
   * Unicode/surrogate lexer properties, AST round-trip properties, and automated differential lexer/parser oracle properties (`HotChocolate.Language` in `HazelnutQL.Core.Tests`).

3. **Mutation Testing** (*Stryker.NET*):
   * Scope: every implemented core module (`AST`, `Parsing`, `Schema`, `Types`, `Validation`, `Execution`), configured in `HazelnutQL.Core.Tests/stryker-config.json`; the break threshold (80 %) is defined there and used unchanged by CI.
   * Automated injection of mutations into the core code (replacing `>` with `>=`, removing `if` conditions, inverting boolean values).
   * Verification that the artificial bugs are caught by the existing unit test suite (aiming for the highest possible *Mutation Score*).

4. **Concurrency tests:** parallel query execution is proven with deterministic gates (`TaskCompletionSource`: every root resolver waits until all of them have started, under a timeout), and sequential mutation execution with an enter/leave log that must never interleave. No `Task.Delay` timing is used.

5. **End-to-End (Validator $\rightarrow$ Coercion $\rightarrow$ Execution Result):**

| Scenario Category | Test Schema / Query Description | What Is Verified |
| :--- | :--- | :--- |
| **Basic Queries** | Schema with fields of type `User(id, name, age)`. Queries for individual scalar fields, nested objects, and `[User]` lists. | Accurate JSON tree construction, field renaming via `Alias`, and support for passing inline arguments. |
| **Parallel vs. Sequential Execution** | Root `Query` whose resolvers wait on each other via `TaskCompletionSource` gates. Root `Mutation` resolvers recording enter/leave events. | Guarantee that `Query` executes in parallel (`Task.WhenAll`), while mutations run strictly sequentially without race conditions. |
| **Variables & Coercion** | Operation with `limit: Int = 10`, `filter: String!`. Passing a variables dictionary via input parameters. | Default value substitution, validation of missing required variables, and type coercion. |
| **Fragments & Inline Fragments** | Queries reusing `fragment UserFields on User`, as well as overlapping fields (*Selection Merging*). | Proper fragment expansion without duplicating requested data. |
| **Polymorphism (Union Types)** | Schema with `SearchResult = Union(User, Article)`. Query with inline fragments `... on User`, `... on Article`. | Behavior of the runtime `ResolveType` function and filtering of matching selections by concrete type. |
| **Directives (`@skip`, `@include`)** | Query with fields annotated with `@include(if: $flag)` and `@skip(if: $flag)` directives. | Complete omission of AST nodes and non-execution of corresponding resolvers under false/true conditions. |
| **Null Bubbling (Bubble-up Nullability)** | Resolver of a required field `name: String!` returns `null` or throws an `Exception`. | Error is recorded in the `errors` array, and `null` recursively bubbles up to the nearest nullable ancestor. |
| **E2E Negative Validation Tests** | Syntactically valid queries that violate schema rules (non-existent fields, scalar with a selection set, cyclic fragments `A -> B -> A`). | `ExecutionResult.Data == null`, presence of specific errors in `Errors`, and resolvers are never invoked. |