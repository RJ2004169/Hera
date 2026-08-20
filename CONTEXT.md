# Hera — Project Context

The file to read first. What exists, how to run it, what was decided and why, and what is
still missing. Kept current as work lands.

**Last updated:** 2026-08-20, after Phase 7. Project A is complete.

---

## What Hera is

A metadata-driven low-code platform, and an ERP built on top of it. You define an entity;
the platform generates its table, API, form, permissions, and document lifecycle without
anyone writing entity-specific code.

Two projects in one:
- **Project A (Phases 0–7)** — the platform. Nearly complete.
- **Project B (Phases 8–9)** — business modules, built *through* the platform rather than
  hardcoded.

---

## Running it

```bash
docker compose up -d          # Postgres, Redis, Meilisearch, MinIO
.\dev.ps1 run                 # stops any running API, builds, starts on :5203
.\dev.ps1 web                 # Vite dev server on :5173
.\dev.ps1 test                # all tests
```

`dev.ps1` exists because a running API locks the build output — `dotnet build` fails with a
file-lock error until it is stopped.

**Seeded logins:** `admin@hera.local` / `admin123`, `user@hera.local` / `user123`,
`guest@hera.local` / `guest123`. Each demonstrates a different permission shape.

**Testing the API:** use `hera-api.http` with the REST Client VS Code extension. Swagger UI
is served at `/swagger` but its Authorize button does not attach the header in this
environment — do not spend time debugging that again.

Resetting: `docker compose down -v` then start the API. Seeding only runs on an empty
database, so a schema or seed change needs the volume dropped to take effect.

---

## Where things live

| Path | What |
|---|---|
| `src/Hera.Core` | Domain models and the expression grammar. No infrastructure dependencies. |
| `src/Hera.Core/Expressions` | Lexer, parser, and the three consumers: SQL compiler, in-memory evaluator, serialisable AST |
| `src/Hera.Infrastructure` | EF Core context, migrations, and services that touch the database |
| `src/Hera.API` | Controllers. `Program.cs` also holds the seed. |
| `src/Hera.Auth` | JWT issuance and validation |
| `web/` | React + Vite frontend |
| `tests/` | xunit; `Hera.Core.Tests` is pure, `Hera.Infrastructure.Tests` uses EF InMemory |

**The metadata tables are hand-coded and fixed.** Everything else — entity tables, their
columns — is generated from them at runtime.

---

## The load-bearing ideas

**Hybrid storage.** Every generated table has fixed system columns plus `custom_data jsonb`.
Built-in entities get real columns for frequently-used fields; fields added later through the
admin API are always JSONB. That is what lets an entity gain a field with no DDL and no
migration. `custom_data` and its GIN index are created unconditionally, because which fields
will exist later is unknowable when the table is built.

**One grammar, several consumers.** A single parser in `Hera.Core.Expressions` feeds the SQL
compiler (filters and row-level permissions), the in-memory evaluator (server-side
validation), and a serialisable AST shipped to the browser (conditional field visibility).
There is deliberately no second parser anywhere — see `PLAN_REVISIONS.md`.

**Grant-only permissions.** Nothing is allowed unless a rule allows it; there are no deny
rules. Access is the union of a user's roles. Field rules narrow the role that declares them;
row rules compile to SQL WHERE so filtering happens in the database.

**Submitted documents are immutable.** This is what makes the lifecycle meaningful rather
than decorative. `AllowsEdit` lives on the workflow state, and both PATCH and DELETE consult
it.

**Concurrent edits are refused, not merged.** Record updates require `If-Match` carrying the
`modified_at` that was read; a stale one gets 412. Required rather than optional, because an
optional safety check leaves the unsafe path as the default.

**Silence is the enemy.** Most defects found in this codebase were not crashes — they were
operations that reported success and did nothing: a filter parsed then discarded, a field
name silently dropped, a concurrent write silently overwritten. Anything that cannot do what
was asked should say so.

---

## Phase status

| Phase | State |
|---|---|
| 0 — Foundation | Done. Its auth shortcut was a live vulnerability; fixed in Phase 3B. |
| 1 — Metadata core | Done |
| 2 — CRUD API + grammar | Done. `filter`/`limit`/pagination were silently no-ops until later. |
| 3 — Permissions | Done: entity, field, and row level, with cache invalidation |
| 4 — Form schema + renderer | Done, including Link fields and child tables |
| 5 — Validation | Done, server-side and client-side |
| 6 — Workflow | Done: Draft → Submitted → Cancelled, plus amend |
| 7 — Admin | Done: metadata write API plus screens for entities, fields, and permissions |
| 8–9 — Modules | Not started |

---

## What is missing

**Blocking a real deployment:**
- `Jwt:SigningKey` must be set via `HERA_JWT_SIGNINGKEY`. The API refuses to start outside
  Development without one, which is intended.
- No refresh tokens; sessions last 60 minutes.
- Two auth systems: OpenIddict is configured but issues nothing, while `/auth/login` is
  hand-rolled. Consolidate before launch.

**Known gaps, deliberate:**
- No `ALTER TABLE` path. Promoting a JSONB field to a real column needs a reviewed migration
  and is not offered from an admin screen — this is the thing the metadata doc says most
  low-code tools get wrong.
- `expand=` (inlining a Link's target into a response) is unbuilt.
- Nested child tables are not supported. One level only.
- Child rows inherit their parent's permissions and have none of their own.
- Elsa and Jint are both deliberately not integrated. Reasoning in `PLAN_REVISIONS.md`.

**Two overdue metadata additions**, both currently guesses standing in for absent metadata:
- `DisplayField` on EntityDefinition — the Link picker guesses a record's label and loads
  only 100 rows.
- `Format` on FieldDefinition — email validation keys off the field name containing "email".

Worth batching into one deliberate change rather than bolting on separately.

---

## Working agreements

- **Verify, do not assert.** Several bugs here looked fine and did nothing: a Table field
  silently becoming a text column, filters being parsed then discarded, a missing
  `custom_data` column. Run the thing and read the output.
- **Fail loudly over silently.** Unmapped enum arms throw rather than defaulting. Hidden
  fields and nonexistent fields return the same error, so the message cannot be used to
  probe.
- **Exercise the hardest shape, not the easiest.** Everything through Phase 4 was validated
  against a four-field entity, which hid three real bugs. There is now an Invoice with a
  Link, a child table, Currency precision, and a lifecycle — use it.
- **The user cannot always test immediately.** `TESTING.md` tracks what needs human eyes,
  marked auto-verified versus needs-eyes.

---

## Companion documents

- `PLAN_REVISIONS.md` — where the phased plan was changed, and why
- `ARCHITECTURE_NOTES.md` — decisions made where the plan was silent; each is overrulable
- `TESTING.md` — the running manual-verification checklist
- `GRAMMAR.md` — the expression language and its consumers
- `Documentation/` — the original design documents (gitignored, local only)
