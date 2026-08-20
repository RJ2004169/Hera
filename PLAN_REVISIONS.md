# Plan Revisions

Changes I made to the phased plan, with the reasoning. The plan is a first-pass sequence to
adjust as you learn — this is what I learned.

---

## Phase 5: drop NCalc, evaluate our own AST

**Plan said:** "server-side NCalc for authoritative `validation`".

**Changed to:** an evaluator that walks the AST our own parser already produces.

NCalc has its own grammar. Using it means either translating our AST into NCalc syntax or
parsing the same text twice with two different parsers. Either way there would be two
grammars that must agree forever — the exact drift risk the single-grammar design exists to
avoid. A rule could then pass validation and not match its own SQL predicate.

Walking the AST is less code, adds no dependency, and cannot disagree with the SQL compiler
because both consume the same parser's output. `ExpressionEvaluatorTests` pins the places
the two could plausibly diverge: null handling and numeric-looking strings.

## Phase 5: ship the parsed tree to the client instead of writing a second parser

**Plan said:** "client-side JS evaluator for instant `dependsOn` feedback"; the form-schema
doc accepted "two independent, from-scratch implementations" as a realistic cost.

**Changed to:** the server ships the parsed tree in the schema; the client evaluates it.

The doc was right that a round trip per keystroke is unacceptable and that a second parser
is a drift risk. It treated those as the only two options. Shipping the tree gets the
instant feedback without the second grammar: the client needs a ~90-line evaluator instead
of a lexer and parser, and there stays exactly one implementation of the grammar.

It also moves failure earlier. A malformed rule is caught when the schema is built, where it
can be reported against the field, instead of silently doing nothing in a browser.

Cost: a slightly larger schema payload, which is cached and versioned anyway.

## Phase 5: constraints before expressions

**Plan framed Phase 5 as expression evaluation.** The larger hole was that `required`, type,
`unique`, and precision were not enforced server-side at all — plain data integrity that
needs no grammar. Anything calling the API directly could write whatever it liked.

Built that first, then layered expressions on top. It also covers child rows, reporting them
as `items[1].quantity` so a bad line item is findable.

One detail the plan could not have anticipated: precision. `numeric(19,2)` silently *rounds*
a third decimal rather than rejecting it, so without an explicit check the number quietly
changes. Now it is refused.

## Phase 5: cut the Jint script tier

**Plan said:** "a first pass at the Jint script tier... gated to trusted (your own) use is
enough", with hardening deferred to pre-launch.

**Changed to:** not building it until something needs it.

An unsandboxed script engine users can author into is a liability even in development, and
"gated to trusted use" is the kind of temporary that becomes load-bearing — exactly what
happened with the Phase 0 auth shortcut, which survived four phases and undermined all of
Phase 3. Nothing currently needs logic beyond the simple grammar. When something does, that
requirement will also say what the sandbox has to defend against.

---

## Structural lessons for the phases ahead

### Introduce a hard entity earlier than Phase 8

Phases 1 through 4 were all validated against Contact: four scalar fields, no relationships,
no nested rows. That was enough to make everything look finished and hid three real bugs — a
Table field silently becoming a text column, Link values failing to bind, and an
unauthenticated metadata endpoint.

The plan puts the first realistic entity in Phase 8 and calls it "an integration test for
everything above it". That is the right instinct placed too late. A days-long spike with one
hard entity found in an afternoon what would otherwise have surfaced weeks of building later.

**Recommendation:** before each phase closes, exercise it against the hardest entity shape it
claims to support, not the easiest.

### Give Phase 0's shortcuts an explicit due date

Phase 0 says "OpenIddict configured for basic login/JWT issuance". What shipped was
unsigned base64 tokens with a comment saying to fix it later. Nothing in the plan ever
scheduled the fix, so it survived into Phase 4 and made the entire permission system
decorative.

**Recommendation:** anything knowingly stubbed gets a named phase to be repaid in. Currently
outstanding: consolidating the two auth systems onto OpenIddict, refresh tokens, and a real
signing-key story for deployment. All in ARCHITECTURE_NOTES.md.

### Two metadata additions are now overdue

Both are guesses standing in for metadata that does not exist:

- **`DisplayField` on EntityDefinition** — the Link picker guesses a record's label from the
  first couple of text fields and loads only 100 rows.
- **`Format` on FieldDefinition** — email validation keys off the field name containing
  "email".

Same shape of fix. Worth batching into one deliberate change to the metadata model rather
than bolting each on separately, since that model is the part the plan calls fixed rather
than dynamic.
