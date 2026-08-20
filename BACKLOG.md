# Backlog

Everything raised as a potential issue, whether or not it was acted on. Nothing gets
dropped because it was mentioned in passing and never picked up.

**How this is maintained:** any time a problem, gap, or risk is identified — in
conversation, in a code review, or while building something else — it lands here
immediately, even if the decision is "not now". Items leave only by being fixed or by being
explicitly closed with a reason.

**Status key:** `OPEN` · `NEXT` (agreed, not started) · `DONE` · `WONTFIX` (closed with reasoning)

---

## Security and deployment

| Status | Item |
|---|---|
| `OPEN` | **Two auth systems.** OpenIddict is configured but issues nothing; `/auth/login` is hand-rolled. Two places to get a security detail wrong. Consolidate before launch. |
| `OPEN` | **No refresh tokens.** Sessions die at 60 minutes with no renewal. |
| `OPEN` | `Jwt:SigningKey` must be set via `HERA_JWT_SIGNINGKEY` outside Development. The API refuses to start without it, but the deployment story has never been exercised. |
| `OPEN` | Security version is cached 10s, so on a multi-node deployment a revoked permission can be honoured for up to 10 seconds. Fine for single-node; revisit if that changes. Redis pub/sub would close it. |

## Platform gaps

| Status | Item |
|---|---|
| `NEXT` | **No cross-row validation.** A parent cannot assert a rule over its child rows. Needed for `sum(lines.debit) == sum(lines.credit)`, and equally for invoice totals and stock movements. Agreed: extend the validation grammar with child aggregates. |
| `NEXT` | **`WorkflowService.CreateAmendmentAsync` bypasses validation** — raw INSERT, no `RecordValidator`. Safe today only because it copies already-valid data. Agreed: consolidate write paths. |
| `OPEN` | **No `ALTER TABLE` path.** Promoting a JSONB field to a real column needs a reviewed migration and is not offered from the admin UI. Deliberate, but it means a field can never become a real column without developer involvement. |
| `OPEN` | **`DisplayField` missing on EntityDefinition.** The Link picker guesses a record's label from its first text fields and loads only 100 rows. Becomes acute in Phase 8 — a Chart of Accounts is almost entirely Link fields. |
| `OPEN` | **`Format` missing on FieldDefinition.** Email validation keys off the field name containing "email". Worth batching with `DisplayField` as one deliberate metadata change. |
| `OPEN` | **`IsTree` is a flag nothing reads.** Needed for the Chart of Accounts. Decided: adjacency list with recursive queries, not materialized path. |
| `OPEN` | **`expand=` unbuilt.** No way to inline a Link's target record into a response; the UI works around it with a second fetch. |
| `OPEN` | **Nested child tables unsupported.** One level only, by choice. Revisit only if a real module needs it. |
| `OPEN` | **Child rows inherit their parent's permissions** and have none of their own, so a column of a line-item grid cannot be hidden the way a parent field can. |
| `WONTFIX` | Elsa Workflows — not integrated. Nothing needs multi-step approval routing yet; "initial integration" without a driving requirement designs against imagined needs. Reopen when a real approval flow appears. |
| `WONTFIX` | Jint script tier — not built. An unsandboxed script engine users author into is a liability, and nothing needs logic beyond the simple grammar. Reopen when something does. |

## Quality and operations

| Status | Item |
|---|---|
| `OPEN` | **The frontend has never been manually verified.** Four phases of UI are type-checked but unclicked. Largest unverified surface in the project. See `TESTING.md`. |
| `OPEN` | **No integration tests against a real database.** Unit tests use EF InMemory; everything touching generated tables or raw SQL is only covered by manual curl runs. |
| `OPEN` | Seeding only runs on an empty database, so any seed change needs `docker compose down -v`. Fine in development, needs thought before there is data worth keeping. |
| `WONTFIX` | Swagger UI's Authorize button does not attach the header in this environment. Use `hera-api.http` with the REST Client extension. Not worth further debugging. |

## Phase 8 — Accounting

| Status | Item |
|---|---|
| `OPEN` | **Trial-balance integrity check.** Sum every posted ledger line; correct books total exactly zero. Anything else means something bypassed the rules, whatever it was. The one check that does not care how the books broke. |
| `OPEN` | **Database-level balance constraint** as a backstop to application validation. Deferred deliberately — revisit before real money moves through the system, not now. |
| `OPEN` | **Multi-currency AR/AP per party.** ERPNext enforces one receivable account per party per company, forcing users to duplicate customers to invoice in two currencies. Documented, unsolved in the leading competitor. Cheap to design correctly from the start, expensive to retrofit. |
| `OPEN` | **E-invoicing compliance** — Peppol, ViDA, and the national format zoo (UBL, Factur-X, FatturaPA, CFDI, MyInvois, ZATCA). Belgium mandatory since Jan 2026, EU-wide by 2030. A hard legal requirement on a moving deadline, and a genuine opening for a metadata-driven system. |
| `OPEN` | **Period close** — soft, hard, and locked states. Posted entries in a closed period must be immutable; corrections become reversing entries in an open period. |

---

## Closed

| Item | Resolution |
|---|---|
| Authentication was forgeable | Unsigned tokens plus an open `/debug/users`. Fixed: signed JWTs, endpoint deleted. |
| `filter` / `limit` / cursor silently ignored | Parsed then discarded. Fixed and tested. |
| SQL injection via `sort=` and `fields=` | Identifiers were quoted, not validated. Fixed: resolved against declared fields. |
| Lost updates on concurrent writes | No concurrency control despite CLAUDE.md specifying it. Fixed: `If-Match` support. |
| Unknown field names silently dropped | A typo looked like a successful save. Fixed: 400 naming the field. |
| Validation rules fired on blank optional fields | An optional field with a rule could never be left empty. Fixed. |
| Database errors surfaced as 500s | Client mistakes blamed on the server. Fixed: translated to 400. |
| `If-Match` was optional, so the unsafe path was the default | Now required on record updates — a PATCH without it gets 428. Frontend sends the version it loaded. |
| `custom_data` created conditionally | An entity created empty then given fields failed at first write. Fixed: unconditional. |
| Fields added after layout never rendered | Present in schema, storing data, invisible. Fixed: adding a field places it. |
| `FieldType.Table` became a text column | Silent DDL fallthrough. Fixed: unmapped types now throw. |
| `BumpAsync` never called | Security-version invalidation was dead code. Fixed: wired to grant and revoke. |
| CI never ran | Wrong branch trigger, and failures were suppressed. Fixed. |
