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
   - Compiled to NCalc for evaluation against record data
   - Runs at save time

3. **Permission predicates** — used in row-level access control
   - Compiled to parameterized SQL WHERE clauses
   - Filters query results by user/role

4. **Field visibility/dependency rules** — used in form layouts
   - Parsed to determine which fields are visible
   - Evaluated client-side and server-side

---

## Implementation

- **Lexer:** `ExpressionGrammar.ExpressionLexer`
  - Tokenizes input string into tokens
  - Handles strings, numbers, operators, identifiers

- **Parser:** `ExpressionGrammar.ExpressionParser`
  - Recursive descent parser
  - Produces AST: `Expression` tree with `BinaryExpression`, `LiteralExpression`, `FieldExpression`

---

## Phase 10 Optimizations (Future)

- [ ] Formal EBNF grammar document (this file)
- [ ] Function support (LENGTH, CONTAINS, DATE comparisons)
- [ ] Nested function calls
- [ ] Array/list literals
- [ ] NULL handling
- [ ] Type coercion rules
