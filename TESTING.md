# Manual Test Checklist

A running list of things built but not yet confirmed by a human. I verify what I can
programmatically (noted per item), but some things only a person can judge — anything
visual, anything about whether the behaviour is actually what you wanted.

**Legend**
- `[ ]` not yet checked by you
- `[x]` you confirmed it
- **auto-verified** — I proved this with a script or test; your pass is a sanity check, not a hunt
- **needs eyes** — nothing automated covers this; genuinely unverified

Setup for API items: `docker compose up -d`, then `dotnet run --project src/Hera.API`.
Use `hera-api.http` with the REST Client extension — the Swagger UI Authorize button
does not attach the header in this environment.
Frontend: `cd web && npm run dev`, then http://localhost:5173.

---

## Form validation (Phase 4B follow-up)

**needs eyes** — no automated coverage; the rules are heuristic in one place.

- [ ] Leave a required field (First Name) empty, tab out → inline error under the field, red border
- [ ] Fix it → error clears as you type, without needing to blur again
- [ ] Type `notanemail` in Email, tab out → format error appears
- [ ] Type a valid email → error clears
- [ ] Click Save with several fields invalid → all errors appear at once, banner counts them
- [ ] Save with everything valid → saves and returns to the list

Worth a specific look: **email detection is a heuristic** on the field name/label
containing "email", because `FieldDefinition` carries no format metadata. If you add a
field like `contact_email` it will validate as an email; a field like `mail_code` will not.
Tell me if that guess is wrong for how you want fields named — the principled fix is a
`format` property on `FieldDefinition`.

## Text contrast (Phase 4B follow-up)

**needs eyes** — this is entirely a judgement call.

- [ ] Login page, list view, and form are all readable
- [ ] **Set your OS to dark mode and reload.** This was the actual bug: the Vite scaffold
      shipped a `prefers-color-scheme: dark` palette that turned headings near-white on our
      light background. The app is now pinned to a light theme regardless of OS setting.
- [ ] Form inputs have dark text on white, not the browser's dark-mode control styling
- [ ] Placeholder text and the credential hint under the login form are readable

## Query parameters (Phase 2 completion)

**auto-verified** — I confirmed each of these against Postgres. Re-check only if something
looks off. Examples are at the bottom of `hera-api.http`.

- [ ] `?filter=first_name=='Alice'` returns only matches (previously filters were ignored entirely)
- [ ] `?limit=2` returns 2 rows with `hasMore: true`
- [ ] Paging with `cursor=` walks every record once — no duplicates, no gaps
- [ ] `?sort=-first_name` reverses order, and paging still works descending
- [ ] Filtering on `phone` works (it lives in JSONB, not a real column)
- [ ] `?filter=nope=='x'` returns 400, not 500

Security checks, all returning 400 with the table intact:
- [ ] `?sort=first_name"; DROP TABLE ent_contact; --`
- [ ] `?fields=id,"; DROP TABLE ent_contact; --`

## Permissions (Phase 3A)

**auto-verified** for the entity level.

- [ ] Log in as `guest@hera.local` / `guest123` → can read, cannot create (403)
- [ ] Log in as `user@hera.local` / `user123` → can create, cannot delete (403)
- [ ] Log in as `admin@hera.local` / `admin123` → everything works

## Schema endpoints (Phase 4A)

**auto-verified**.

- [ ] `GET /api/meta/contact` returns fields with types and required flags
- [ ] `GET /api/meta/contact/layout/Form` returns sections with their fields

## CRUD round trip

**auto-verified** after the JSONB and quote-corruption fixes.

- [ ] Create a contact **with a phone number** (this used to fail — phone is JSONB-backed)
- [ ] Open it for editing → phone loads with its saved value
- [ ] Change nothing, Save, reopen → no `\"` corruption creeping into the text
- [ ] Edit only the name, Save → phone survives untouched

## Authentication (security fix)

**auto-verified** — I confirmed the bypass and then confirmed the fix. Worth re-running
yourself because of what it was.

Tokens were unsigned base64, and `/debug/users` was unauthenticated and returned user ids
*and* password hashes. Chaining those gave full admin access with no credentials. Tokens
are now signed JWTs and `/debug/users` is gone.

- [ ] `curl http://localhost:5203/debug/users` → 404
- [ ] A hand-made token `base64("sub=<any-guid>|role=Admin")` → 401
- [ ] Logging in normally still works, and the token now looks like a JWT (`eyJ...`)
- [ ] Editing a real token's signature → 401
- [ ] `GET /Metadata/entities` without a token → 401 (was open)

**Your call needed:** `Jwt:SigningKey` is set in `appsettings.Development.json` with an
obvious dev placeholder. For anything deployed, set it via environment
(`HERA_JWT_SIGNINGKEY`) — the API refuses to start outside Development without one.

## Field-level and row-level permissions (Phase 3B)

**auto-verified** end to end. The Guest role is seeded narrowed on both axes: it may read
only `first_name`/`last_name`, and only rows where `last_name == 'Test'`.

- [ ] Log in as guest → list shows only "Test" rows, and no email/phone column
- [ ] Log in as admin → all rows, all fields
- [ ] As guest, `?filter=email=='x'` → 400 "Unknown field" (it exists but is hidden; saying
      so would confirm it)
- [ ] As guest, `?sort=email` → 400
- [ ] As guest, `?fields=first_name,email` → returns first_name only, no error
- [ ] As guest, fetch a hidden row by its id directly → 404
- [ ] `GET /api/meta/contact` as guest → only two fields, each marked `"access": "read"`

The row rule (`last_name == 'Test'`) is a **demo, not a policy**. A realistic ownership
rule (`owner_id == current_user`) needs an owner column on the entity — a schema decision
I did not want to make unilaterally. The compiled-SQL path is identical either way.

## List pagination (frontend)

**needs eyes**.

- [ ] Create more than 25 contacts → list shows 25 with a "Load more" button
- [ ] "Load more" appends the next page without repeating or skipping rows
- [ ] Row count reads "N records so far" while more remain

## Link fields and child tables (hard-entity spike)

**auto-verified** on the API. The **frontend is needs eyes** — I type-checked it but have
not clicked through it.

A second seeded entity, Invoice, exercises what Contact never did: a Link to a contact, a
child table of line items, Currency with precision, and a submittable flag. Log in as admin
and use the Invoice link in the top nav.

API, already confirmed:
- [ ] `GET /api/meta/invoice` shows `linkEntity` on customer, and `childEntity` plus inline
      `childFields` on items
- [ ] Creating an invoice with items stores parent and children together
- [ ] Reading one by id returns its items in order; the **list** view omits them (avoiding
      a query per row)
- [ ] Sending a different items array replaces the whole set
- [ ] Updating *without* an items key leaves items alone — the case that would otherwise
      silently delete every line item on a partial update
- [ ] Sending `"items": []` deletes them all
- [ ] A customer id that does not exist → 400
- [ ] A bad value in a child row → 400, and **nothing** is written: the parent field change
      rolls back with the child rows
- [ ] `?sort=items` → 400, since a child table cannot be sorted on

Frontend, unverified:
- [ ] The top nav lists Contact and Invoice, built from metadata rather than hardcoded
- [ ] Logging in as guest shows only Contact in the nav
- [ ] The invoice form shows Customer as a dropdown of contacts, not a raw id box
- [ ] The Items grid renders columns from the schema, with Add row and per-row remove
- [ ] Saving an invoice with rows round-trips; reopening shows them in order

**Worth your judgement:** the Link dropdown labels each option using the target entity's
first couple of text fields, because nothing in the metadata says which field is a record's
display name. It also loads only the first 100 records. A `DisplayField` on
EntityDefinition would fix both properly — see ARCHITECTURE_NOTES.md.

## Server-side validation and conditional fields (Phase 5)

**auto-verified** on the API. **Frontend needs eyes.**

The seeded Invoice now carries real rules: `discount_pct` must be 0–100, a line item's
`quantity` must be above 0, and `discount_reason` only appears once a discount is entered.

API, already confirmed:
- [ ] `POST /api/v1/data/invoice` with `{}` → 400 naming each missing required field
- [ ] A non-date in `invoice_date` and text in `total` → 400 naming both
- [ ] `discount_pct: 150` → 400 quoting the rule it broke
- [ ] `total: 10.555` on a 2-decimal Currency → 400. Worth noting: Postgres would have
      silently *rounded* this, so without the check the number changes without anyone
      being told
- [ ] A bad line item → 400 addressed as `items[1].quantity`, so it is findable
- [ ] A duplicate contact email → 400 naming the field, rather than a 500 quoting a
      Postgres index name
- [ ] `PATCH {"total": 88.25}` succeeds without demanding the other required fields
- [ ] `PATCH {"reference": ""}` → 400, since blanking a required field is different from
      not touching it

Frontend, unverified:
- [ ] On the Invoice form, Discount Reason is hidden until Discount % is above 0
- [ ] Entering 150 in Discount % shows the rule error inline
- [ ] Clearing Discount % hides Discount Reason again, and any value typed into it is not
      saved

## Workflow (Phase 6)

**auto-verified** on the API. **Frontend needs eyes.**

Invoice is submittable, so it carries Draft → Submitted → Cancelled, with amend producing a
new draft. The User role has Submit but deliberately *not* Cancel, so the split between the
two is visible. Examples at the bottom of `hera-api.http`.

API, already confirmed:
- [ ] A new invoice is Draft and editable, with `submit` the only move available
- [ ] After submit, editing returns **409**, not a silent no-op
- [ ] After submit, deleting also returns 409
- [ ] Submitting twice → 400, listing what *is* possible from here
- [ ] The value really is unchanged after a refused edit
- [ ] As `user@hera.local`, cancel → 403, and their transition list is empty
- [ ] As admin, cancel works
- [ ] Amend returns a **new** id, carrying the fields and the line items
- [ ] The original stays Cancelled and non-editable; the amendment is a fresh editable Draft

Frontend, unverified:
- [ ] Opening a saved invoice shows a state badge and the available action buttons
- [ ] After Submit the form goes read-only with an explanatory banner, and Save disappears
- [ ] Amend navigates to the new draft
- [ ] Logging in as `user@hera.local` shows Submit but no Cancel button

**The point of all this** is that a submitted document stops being editable. Without that
enforced, the state value moves but nothing about the record is actually protected — the
lifecycle would be decoration. That is why the refused-edit checks above matter more than
the happy path.

## Admin / metadata write API (Phase 7 backend)

**auto-verified.** No admin UI yet, so this is API-only for now.

Everything below was previously reachable only by editing the seed script. Examples at the
bottom of `hera-api.http`.

- [ ] `POST /api/admin/entities` defines an entity and it is immediately usable — table,
      form layout, and lifecycle all created
- [ ] `POST .../fields` adds a field; the schema version bumps and the field appears on the
      default form layout
- [ ] The new entity accepts records, enforces a rule authored through the API, and is
      filterable on its JSONB fields
- [ ] As guest, every admin endpoint → 403
- [ ] Granting a permission takes effect **immediately**, not after the five-minute
      permission cache; revoking likewise
- [ ] An entity or field name carrying SQL is rejected, since these become identifiers

Two bugs this flow exposed, both now fixed and worth re-checking:
- A field added after the layout existed never appeared on the form — present in the schema,
  storing data, invisible.
- `custom_data` was only created when an entity already had a JSONB field, so an entity
  created empty then given fields failed at the first write.

## Admin UI (Phase 7)

**Endpoints auto-verified. The screens themselves are needs eyes** — type-checked, not
clicked through.

Log in as admin; an **Admin** link appears in the top nav. It does not appear for
`guest@hera.local`, because whether to show it comes from `/api/admin/me` rather than a
hardcoded role name.

- [ ] **Entities** lists everything including `invoice_item`, which the main nav hides
- [ ] **New Entity** creates one and jumps straight to its editor
- [ ] Adding a field to the new entity, then visiting its record list, shows the field —
      the add both defines it and places it on the form
- [ ] A validation rule typed into the field form is enforced on the next record you save
- [ ] Seeded fields show **locked** instead of Remove, because they are Column-backed and
      dropping one needs a reviewed migration
- [ ] Fields you added yourself can be removed; re-adding one brings its data back, since
      removal drops the definition and not the stored values
- [ ] **Permissions** grants and revokes take effect immediately, not after five minutes
- [ ] A role with no grants shows the default-deny explanation rather than an empty grid

**Worth a look:** the permissions screen is a list of grants, not a checkbox matrix. The
model is grant-only — a rule exists or it does not, and there is no "denied" state. A matrix
of empty boxes would imply deny rules exist, which they deliberately do not. Tell me if that
reads wrong to you.

## Edge cases and hardening

**auto-verified** — each of these was a real defect found by stress-testing the running
system, and each now has a regression test. Re-check only if something looks wrong.

Five of the six were silent: the response said success.

- [ ] `PATCH` with `If-Match: <modified_at>` succeeds; a second writer holding the same
      stale value gets **412** instead of quietly overwriting the first
- [ ] Reads return `modified_at`, which is the value you send back in `If-Match`
- [ ] A field name that does not exist (`frist_name`) → 400 naming it, rather than a
      cheerful 201 that stored nothing
- [ ] Posting a record you just loaded — including `id` and `modified_at` — still works,
      because echoing system columns is not a typo
- [ ] A null character in a text value → 400, not a 500 quoting a Postgres encoding error
- [ ] A number too large for its column → 400
- [ ] `?cursor=notbase64!!` → 400. A cursor whose anchor row was deleted still pages fine.
- [ ] An invoice with **no** discount saves cleanly, even though `discount_pct` carries a
      range rule — a rule constrains a value that exists, it does not make one mandatory
- [ ] That same rule still rejects `discount_pct: 150`

`If-Match` is now **required** on record updates, so the safe path is the default rather
than something a caller has to remember:
- [ ] A `PATCH` with no `If-Match` → **428**, naming what is missing
- [ ] The frontend sends it automatically, so editing through the UI is unaffected
- [ ] Admin metadata edits (`/api/admin/...`) do not need it — they are not record writes

**Worth trying by hand:** open the same record in two browser tabs, save in one, then save in
the other. The second should be refused rather than quietly discarding the first edit.

---

## Known gaps, deliberately not built yet

Not bugs — scope I have not reached. Listed so nothing gets mistaken for broken.

- `expand=` (inlining a Link's target record into a response) is unbuilt. The Link
  dropdown works around it by fetching the target entity separately.
- Nested child tables (a child table inside a child table) are not supported, by choice
- Child rows inherit their parent's permissions; they have no rules of their own
- The Jint script tier for logic beyond the simple grammar is deliberately not built.
  See PLAN_REVISIONS.md.
- Elsa Workflows for multi-step approval routing is not integrated. The built-in state
  machine covers the documented lifecycle; see PLAN_REVISIONS.md.
- Admin UI for defining entities is unbuilt — Phase 7
- No refresh tokens: access tokens last 60 minutes and then you log in again
- `/auth/login` issues tokens directly instead of going through OpenIddict, so there are
  two auth systems configured where there should be one. See ARCHITECTURE_NOTES.md.
