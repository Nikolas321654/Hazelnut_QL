# 🌰 Hazelnut_QL

> **Autonomous Algorithmic GraphQL Execution Engine for .NET**
>
> Implemented as a pure Class Library with zero dependencies on third-party frameworks, database ORMs, HTTP transports, or reflection.

[![CI/CD Pipeline](https://github.com/Nikolas321654/Hazelnut_QL/actions/workflows/ci.yml/badge.svg)](https://github.com/Nikolas321654/Hazelnut_QL/actions/workflows/ci.yml)

---

## 📌 Overview

**Hazelnut_QL** is a deterministic GraphQL execution engine targeting the **[GraphQL Specification, September 2025 edition](https://spec.graphql.org/September2025/)** (see [Specification Compliance](#-specification-compliance-matrix) for scope and known deviations). Built from the ground up, it handles the entire query lifecycle—from lexical scanning and recursive descent syntax parsing to static validation and asynchronous tree execution.

This project is an algorithmic compiler frontend and tree evaluator engineered with structural safety, type soundness, and predictability at its core:

* **No Reflection Overhead (`System.Reflection`):** Schema definitions and resolvers are wired explicitly via a declarative Fluent API / Schema Builder, ensuring zero startup scanning cost.
* **Strict Unidirectional Pipeline:** Queries flow deterministically through five discrete, testable pipeline stages.
* **Algorithmic Static Validation:** Queries are analyzed before execution using AST Visitors, including Depth-First Search (DFS) three-color graph cycle detection for fragments.
* **Spec-Compliant Bubble-Up Nullability:** Runtime field resolver failures in non-null contexts cascade safely up the tree according to GraphQL specification semantics.

---

## 🚀 Execution Pipeline

Every GraphQL operation transitions strictly in one direction through five decoupled stages:

```mermaid
flowchart TD
    %% Input data and linear parsing pipeline
    InQuery["[ Query Document ]"] --> L["[ 1. Lexer ]"]
    L --> T["[ Tokens ]"]
    T --> P["[ 2. Parser ]"]
    P --> AST["[ AST ]"]
    AST --> V["[ 3. Validator ] (Visitor)"]

    %% Variable coercion runs only on a valid document
    V -->|"(If validation succeeds)"| C["[ 4. Variable Coercion ]"]
    InVars["[ Variables Dictionary ]"] --> C

    %% Transition to execution on successfully coerced variables
    C -->|"(If coercion succeeds)"| E["[ 5. Execution Engine ]"]

    %% Schema and resolvers input
    InSchema["[ Schema + Resolvers ]"] --> E

    %% Final output
    E --> Res["[ ExecutionResult (JSON) ]"]

    %% Node styling
    style InQuery fill:#ffffff,stroke:#333,stroke-width:1.5px
    style InVars fill:#ffffff,stroke:#333,stroke-width:1.5px
    style InSchema fill:#ffffff,stroke:#333,stroke-width:1.5px
    style L fill:#f8f9fa,stroke:#333,stroke-width:1.5px
    style T fill:#f8f9fa,stroke:#333,stroke-width:1.5px
    style P fill:#f8f9fa,stroke:#333,stroke-width:1.5px
    style AST fill:#f8f9fa,stroke:#333,stroke-width:1.5px
    style C fill:#f8f9fa,stroke:#333,stroke-width:1.5px
    style V fill:#f8f9fa,stroke:#333,stroke-width:1.5px
    style E fill:#f8f9fa,stroke:#333,stroke-width:1.5px
    style Res fill:#ffffff,stroke:#333,stroke-width:1.5px
```

### Pipeline Breakdown:

1. **Lexer (Lexical Analysis):** Single-pass Finite State Machine (FSM). Strips comments (`# ...`), whitespace, commas and the BOM while tracking accurate line and column coordinates (CR LF, CR and LF each end a line) for rich error reporting. Supports block strings and `\uXXXX` / `\u{...}` escapes.
2. **Parser (Syntactic Analysis):** Deterministic Recursive Descent Parser with 1-token lookahead and a shared nesting-depth guard (default 64). Translates the token stream into an immutable, typed **Abstract Syntax Tree (AST)** rooted at `DocumentNode`.
3. **Validation Engine:** Visitor-based static analyzer. Enforces known type names, leaf field constraints, variable rules, and traverses fragment spreads using a 3-color (White/Gray/Black) DFS graph traversal to catch recursive cycle definitions before running resolvers.
4. **Variable Coercion:** Validates external input variables against AST `VariableDefinitions`, ensuring type compatibility and injecting default values.
5. **Execution Engine:**
    * **Query:** Evaluates root fields concurrently via asynchronous tasks (`Task.WhenAll`).
    * **Mutation:** Executes root fields in strict serial sequence (`await` loop) to prevent state mutations and race conditions.
    * **Selection Merging:** Combines overlapping selections and fragments at the same depth into unified result sets (one `CollectFields` routine, with a depth limit measured after fragment expansion).
    * **Directive Evaluation:** Inspects `@skip(if: ...)` and `@include(if: ...)` flags before resolving field nodes.
    * **Bubble-up Nullability:** If a field marked as `NonNullType` resolves to `null` or throws an exception, the nullability failure bubbles up recursively to the nearest nullable ancestor.

---

## 🛠 Build & Test

```bash
dotnet build HazelnutQL.Core.sln
dotnet test HazelnutQL.Core.sln
```

## 🛠 Solution Architecture

To keep boundaries clean and avoid circular build dependencies, the solution is organized into an algorithmic core library and test suites:

```text
HazelnutQL.Core.sln
│
├── 📁 HazelnutQL.Core/
│   └── 📁 src/HazelnutQL.Core/         # Pure .NET Class Library (Zero external dependencies)
│       ├── 📁 AST/                     # DocumentNode, FieldNode, SelectionSetNode, etc.
│       ├── 📁 Parsing/                 # Lexer, Parser, Token, TokenKind, SourceLocation
│       ├── 📁 Schema/                  # TypeSystem namespace: Schema, SchemaBuilder, FieldDefinition, ArgumentDefinition
│       ├── 📁 Types/                   # ObjectType, ScalarType, ScalarTypes, UnionType, ListType, NonNullType
│       ├── 📁 Validation/              # ValidationEngine, ValidationContext, Rules (Visitor, DFS Cycle Detection, Overlapping Fields)
│       └── 📁 Execution/               # GraphQLEngine (primary facade), ExecutionEngine, ExecutionLimits, CoercedVariables, VariableCoercer, FieldCollector
│
└── 📁 HazelnutQL.Core.Tests/           # Automated test suite (xUnit, FsCheck, Stryker.NET)
    ├── 📁 Parsing/                     # Lexer & Parser tests
    ├── 📁 Schema/                      # Type system & Schema tests
    ├── 📁 Validation/                  # Rule compliance & cycle detection tests
    ├── 📁 Execution/                   # Variable coercion & end-to-end execution tests
    └── 📁 Properties/                  # Property-based tests (FsCheck)
```

---

## 🛡 Testing Strategy

Engine correctness and boundary resilience are checked through a three-tier quality verification process. What each tier covers **today**:

1. **Unit Testing (xUnit):**
    * Lexer edge cases (unterminated strings, invalid unicode escapes, unexpected EOF, positions).
    * Parser AST construction (`Parsing/ParserTests.cs`).
    * Type system and schema construction checks (`Schema/TypeSystemTests.cs`).
    * Validation rules (`Validation/ValidationTests.cs`) and variable coercion (`Execution/VariableCoercerTests.cs`).
    * End-to-end scenarios including bubble-up null propagation, unions, directives, and concurrency semantics proven with `TaskCompletionSource` gates (no timing-based assertions).
2. **Property-Based Testing (FsCheck):**
    * Lexer invariants (token spans, a single EOF token, determinism, name/number/escape round trips).
    * Generated nested queries (random depth, optional alias) over a recursive schema: *the result shape mirrors the requested selection tree*.
    * Validator resilience against a 300-level nested AST (bounded walk instead of `StackOverflowException`).
    * Unicode/surrogate lexer properties, AST round-trip properties, and automated differential lexer/parser oracle properties against `HotChocolate.Language` (`Properties/OracleDifferentialTests.cs`, test-project only).
3. **Mutation Testing (Stryker.NET):**
    * Scope configured in `HazelnutQL.Core.Tests/stryker-config.json`: `AST`, `Parsing`, `Schema`, `Types`, `Validation`, `Execution`.
    * The break threshold (80 %) is defined only in that file; CI uses it unchanged.

```powershell
cd HazelnutQL.Core.Tests
dotnet tool restore
dotnet tool run dotnet-stryker
```

---

## 📜 Specification Compliance Matrix

Baseline: **GraphQL Specification, September 2025 edition**. ✅ = implemented and covered by tests in this repository; 🟡 = implemented with the listed limitation; ❌ = not supported.

| Feature | Status | Notes |
| :--- | :---: | :--- |
| **Document Parsing** | 🟡 | Operations, field aliases, arguments, directives (including constant directives on variable definitions). Descriptions on executable definitions are not supported yet |
| **Fragments** | ✅ | Named fragments and inline type conditionals (`... on Type`) |
| **Cycle Detection** | ✅ | DFS 3-color graph traversal preventing infinite fragment expansion |
| **Scalar Types** | ✅ | `Int`, `Float`, `String`, `Boolean`, `ID` with separate input (`ParseValue`) and result (`Serialize`) coercion |
| **Type Wrappers** | ✅ | `NonNullType` (`!`) and `ListType` (`[...]`) |
| **Polymorphism** | 🟡 | `UnionType` with type resolvers; interfaces are not supported |
| **Execution Order** | ✅ | Parallel `Query` execution (`Task.WhenAll`), sequential `Mutation` |
| **Null Safety** | ✅ | Recursive Bubble-up nullability cascading |
| **Nesting & Work Limits** | ✅ | Unified `ExecutionLimits`: parser depth 64, type depth 64, expanded depth 256, value depth 128, validation work budget 500,000 |
| **Validation Rules** | ✅ | 17 Spec September 2025 rules (including `OverlappingFieldsCanBeMergedRule`, `ValuesOfCorrectTypeRule`, `NoUnusedFragmentsRule`, `NoFragmentCyclesRule`) |
| **Subscriptions, SDL, Introspection, Input Objects, Enums** | ❌ | Out of scope |
