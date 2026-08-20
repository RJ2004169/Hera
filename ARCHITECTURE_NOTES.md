# Architecture Notes

Decisions I made or deferred while implementing, where the plan was silent, ambiguous, or
where I think it should change. Each one is a thing you may want to overrule.

---

## 1. Authentication was forgeable — replaced with signed JWTs

**Status: fixed.** Flagging it because it changes how much the earlier phases can be trusted.

`/auth/login` issued `base64("sub=<guid>|email=...|role=Admin")` with no signature. Nothing
verified it, so any caller could mint a token asserting any user id. `DebugController` was
unauthenticated and returned every user's id *and* password hash, which supplied the guid.
Together: full admin access with no credentials. I confirmed the chain worked before fixing it.

This mattered more than it looked, because Phases 3A and 3B build permission checks on top of
`GetUserId()`. Careful permission logic over a forgeable identity is decoration.

Now: HMAC-SHA256 JWTs via `JwtTokenService`, validated by the standard JwtBearer middleware,
with `[Authorize]` on every controller. `DebugController` is deleted.

**Needs your decision:** `Jwt:SigningKey` is a placeholder in `appsettings.Development.json`.
The API refuses to start outside Development without a real one — set `HERA_JWT_SIGNINGKEY`.

## 2. Two auth systems where there should be one

OpenIddict is registered (per the stack decision in CLAUDE.md) but issues nothing. The real
tokens come from a hand-rolled `/auth/login`. That is two things to keep correct and two
places to get a security detail wrong.

**Recommendation:** move `/auth/login` onto OpenIddict's password-flow token endpoint and
delete the custom issuance. I did not do it as part of a security fix — swapping the whole
auth stack while closing a live hole is how you end up with neither working. Worth doing
before Phase 6, and definitely before launch.

## 3. `GrantLevel` removed from `PermissionRule`

It was an enum `None | Own | All` that nothing consumed. `Own` was a sketch of row-level
scoping, which `ConditionExpression` now does properly and generally. A column that looks
like it enforces something but does not is worse than no column.

Dropped in the `FieldAndRowLevelPermissions` migration. EF flagged possible data loss; every
existing row held the default `All`.

## 4. Field-level permission semantics

The plan says field rules "narrow entity-level, never granting beyond it" without saying how
they combine. What I implemented:

- A role with **no** field rules for a permission keeps the full entity-level grant.
- A role with **any** field rules is narrowed to exactly those fields.
- Across roles, grants **union** — so holding one unrestricted role makes the restriction moot.

That last point is the one to check against your intent. It follows from "grant-only, union
across roles", but it means you cannot restrict someone by adding a narrow role; you have to
narrow every role they hold. The alternative (intersect restrictions) would be deny-by-
addition, which contradicts the grant-only model. Unit tests in
`tests/Hera.Infrastructure.Tests/PermissionServiceTests.cs` pin the current behaviour.

## 5. Hidden fields are omitted, not marked hidden

The form-schema doc proposed `"access": "write" | "read" | "hidden"` per field. I emit
`write` and `read`, and drop unreadable fields from the response entirely.

Returning a field marked `hidden` tells the caller it exists, which is itself a disclosure.
For the same reason, filtering or sorting on a hidden field returns `Unknown field 'x'` —
the same message as a field that genuinely does not exist.

Cost: a layout can reference a field the schema omits. The renderer already skips unknown
fields, so this degrades cleanly.

## 6. Filters and sorts are checked against readable fields

Not in the plan, but hiding a field from the response is not enough. A caller who can filter
on a hidden field can extract it a comparison at a time — `salary > 100000`, watch which rows
return, narrow. Same for sorting, which leaks relative ordering. Both are now rejected.

## 7. Security-version caching trades a small staleness window

Resolved permissions are cached for 5 minutes, keyed by a DB counter bumped on any permission
change. Reading that counter per request would cost a query and cancel out the saving, so the
counter itself is cached for 10 seconds.

**The consequence:** on a single node a change takes effect immediately. Across multiple
nodes, another node can honour a revoked permission for up to 10 seconds. Acceptable for the
self-hosted single-node target, and worth revisiting if the deployment story changes — Redis
pub/sub for invalidation would remove the window.

Nothing calls `BumpAsync()` yet, because there is no UI or API for editing permissions. It
must be wired in when Phase 7 builds one, or changes will not take effect for 5 minutes.

## 8. Keyset pagination, not OFFSET

`?cursor=` carries the last row's sort values, base64url encoded, and the next page seeks past
them. An `id` key is always appended so the sort is a total order — without a tiebreaker,
keyset paging silently skips or repeats rows whose sort values tie.

OFFSET would have been less code but degrades on large tables and shifts rows under the reader
when data changes mid-pagination.

## 9. Email validation is a heuristic

Client-side validation treats a `Data` field as an email when its name or label contains
"email". `FieldDefinition` has no format metadata, so there is nothing better to go on.

**Recommendation:** add a `Format` property to `FieldDefinition` (email, url, phone, regex).
It is a small metadata change that removes the guessing and gives the server something to
validate against too. I did not add it unilaterally because it touches the core metadata
model, which is the part of the system the plan calls fixed rather than dynamic.

## 10. Client-side validation is not a guarantee

Worth stating plainly: there is no server-side validation. The API accepts values the browser
would reject, and anything calling the API directly bypasses the rules entirely. Phase 5
covers this (NCalc server-side) — until then, treat validation as a convenience for humans
rather than a constraint on data.

---

## 11. Link fields are soft references, not foreign keys

The plan left this open. Link values get an index but no FK constraint; existence is checked
in application code on write.

A real FK would be stronger, but it couples entity creation order (you cannot define an
entity that links to one that does not exist yet), complicates deletes, and fights the
dynamic-table story where entities appear at runtime. The cost of the choice is one lookup
per link on write, and the possibility of a dangling id if a target is deleted directly in
the database.

**Revisit if** referential integrity turns out to matter more than authoring flexibility —
Accounting in Phase 8 is where that pressure will first show up.

## 12. Child tables: replace-the-set, and what an omitted field means

A Table field has no column on its parent. Rows live in the child entity's own generated
table with `parent_id` and `idx`, indexed together. The child entity is named in the field's
`Options`, the same slot a Link uses for its target.

Writes replace the full set, per the plan. Diffing would need stable client-side row
identity and would still have to decide what an omitted row means.

**The subtle part:** a Table field the request does not mention is left untouched, rather
than treated as an empty array. Without that, `PATCH {"reference": "X"}` would silently
delete every line item. `"items": []` still means delete them all — the distinction is
between absent and empty, which is exactly the distinction JSON is bad at and worth being
deliberate about.

Parent and child writes share one transaction. Verified: a bad child row rolls back the
parent's field change too.

**Not supported, by choice:** nested child tables. One level keeps the schema shape, the
grid, and the write path simple. Revisit only if a real module needs it.

## 13. Child rows inherit their parent's permissions

A child row has no rules of its own — if you can read the invoice you can read its lines.
This matches how they are edited (only ever through the parent) and avoids a second
permission resolution per row.

**The gap:** you cannot hide a column of the line-item grid the way you can hide a field on
the parent. If that turns out to matter, field-level rules on the child entity would need
resolving during child load.

## 14. Link display names are guessed

`LinkInput` labels each option from the target entity's first couple of text fields, and
loads only the first 100 records. Both are placeholders: nothing in the metadata says which
field is a record's display name, or how to search a large target.

**Recommendation:** add `DisplayField` to EntityDefinition. That turns the label into a
lookup rather than a guess, and makes a typeahead against `?filter=` possible instead of
loading a page of candidates up front. Same class of gap as the `Format` property in note 9
— both are small additions to the metadata model that remove guesswork, and both are worth
batching into one deliberate change rather than bolting on separately.

## 15. Navigation is metadata-driven and permission-filtered

The top nav is built from `/Metadata/entities`, so defining an entity makes it reachable
without touching the frontend. That endpoint now filters to entities the caller can read and
excludes child tables — previously it was unauthenticated and returned every entity with all
its fields, which is disclosure in its own right.

## 16. Optimistic concurrency is opt-in via If-Match

CLAUDE.md specified optimistic concurrency on `modified_at`. It had never been built, so two
people editing the same record both succeeded and the later write silently discarded the
earlier one — no error, nothing in the response to suggest anything was lost. Confirmed by
firing five concurrent writes at one field: one won, four vanished without trace.

A caller now sends `If-Match: <modified_at>` and the update is restricted to that version;
a stale one gets 412 with an instruction to reload. Reads return `modified_at` so there is
something to send back.

**Opt-in rather than mandatory**, which is the uncomfortable part: omitting the header keeps
the old last-write-wins behaviour. Requiring it would break every existing caller. The
frontend should adopt it, and once it has, requiring it is a one-line change worth making.

## 17. Unknown field names are rejected rather than ignored

Sending `frist_name` used to succeed and store nothing. In a system where fields are defined
at runtime, a typo and a renamed field look identical from the client, and "saved
successfully" while dropping the value is the worst possible answer.

Now a 400 naming the field. System columns (`id`, `modified_at`, and so on) are still
accepted and ignored, because a form that loaded a record and posts it back whole will
legitimately include them — that is an echo, not a typo.

## 18. Database rejections are translated, not leaked

Constraint violations, overflows, and encoding errors surfaced as 500s quoting a Postgres
SQL state. Those are the caller sending something invalid, not the server breaking. They map
to 400 with a plain sentence. NUL characters are caught earlier still, at the JSON boundary.

## 19. A malformed cursor is an error; a stale one is not

They had been treated the same, both silently restarting from page one — which is how a
paging client loops forever without ever being told why.

A cursor that does not decode is now a 400. A cursor that decodes but no longer matches any
row still works, because the seek is by value: a page whose anchor row was deleted simply
continues from where those values would have been. Verified.

## 20. A rule does not fire on a field left blank

`discount_pct >= 0 and discount_pct <= 100` rejected every invoice with no discount, because
comparisons against null are false. An optional field with a rule could never be left empty.

Rules are now skipped unless every field they mention has a value. Whether a value is
required is what `IsRequired` is for; a rule constrains a value that exists. The client-side
check already worked this way, so the two had been disagreeing — a form would save something
the API then refused.
