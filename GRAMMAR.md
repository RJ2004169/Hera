# Hera Expression Grammar Specification

**Version:** 1.0  
**Status:** Phase 2 implementation (basic, no functions)  
**Used for:** Filters, validation rules, permissions, field visibility

---

## Grammar (EBNF)

```
Expression     ::= OrExpr
OrExpr         ::= AndExpr ("or" AndExpr)*
AndExpr        ::= ComparisonExpr ("and" ComparisonExpr)*
ComparisonExpr ::= Primary (CompOp Primary)?
Primary        ::= "(" OrExpr ")" | Literal | FieldRef
CompOp         ::= "==" | "!=" | ">" | "<" | ">=" | "<="
Literal        ::= String | Number
FieldRef       ::= Identifier
String         ::= "'" [^']* "'" | '"' [^"]* '"'
Number         ::= [0-9]+ ("." [0-9]+)?
Identifier     ::= [a-zA-Z_] [a-zA-Z0-9_]*
```

---

## Examples

### Valid expressions
```
customer_type == 'Wholesale'
status != 'Cancelled' and amount > 1000
(field1 == 'A') or (field2 >= 100)
owner == current_user
discount_pct >= 0 and discount_pct <= 100
```

### Invalid (not supported, Phase 2)
```
LENGTH(name) > 5              # No functions
status IN ('Draft', 'Submitted')  # No IN operator
```

---

## Four Compilation Targets

The same grammar compiles to four targets:

1. **Client-side filtering** — used in `GET /api/data/{entity}?filter=...`
   - Parsed and evaluated in JavaScript
   - Quick feedback for invalid expressions

2. **Server-side validation** — used in form rules
   - Evaluated by walking this grammar's own AST (`ExpressionEvaluator`), not NCalc
   - NCalc would have meant a second grammar to keep in step; see PLAN_REVISIONS.md
   - Runs at save time and is the authoritative check

3. **Permission predicates** — used in row-level access control
   - Compiled to parameterized SQL WHERE clauses
   - Filters query results by user/role

4. **Field visibility/dependency rules** — used in form layouts
   - Parsed server-side; the tree ships in the schema as `dependsOn.ast`
   - The client evaluates that tree, so there is no second parser to drift

---

## Implementation

- **Lexer:** `ExpressionGrammar.ExpressionLexer`
  - Tokenizes input string into tokens
  - Handles strings, numbers, operators, identifiers

- **Parser:** `ExpressionGrammar.ExpressionParser`
  - Recursive descent parser
  - Produces AST: `Expression` tree with `BinaryExpression`, `LiteralExpression`, `FieldExpression`

- **SQL compiler:** `ExpressionSqlCompiler` — target 1 (client-supplied API filters) is built;
  the same class is what target 3 (row-level permission predicates) will reuse.
  - Emits a parameterised WHERE fragment; literals are always bound, never inlined
  - Resolves every identifier against the entity's `FieldDefinition`s, rejecting unknown
    fields, so an expression cannot name an arbitrary column
  - Routes `StorageMode.JsonbKey` fields to `custom_data->>'name'`, adding a cast for
    numeric, date, and boolean types so they don't compare as text
  - Coerces literals to the CLR type of their field, so the driver binds the right SQL type
  - Covered by `tests/Hera.Core.Tests/ExpressionSqlCompilerTests.cs`

---

## Phase 10 Optimizations (Future)

- [ ] Formal EBNF grammar document (this file)
- [ ] Function support (LENGTH, CONTAINS, DATE comparisons)
- [ ] Nested function calls
- [ ] Array/list literals
- [ ] NULL handling
- [ ] Type coercion rules
