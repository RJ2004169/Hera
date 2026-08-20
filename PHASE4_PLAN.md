# Phase 4 — Form Schema & React Renderer

## Phase 4A — Backend: Form Schema Storage & API (This Sprint)

### Database Schema
- [ ] Create `FormLayout` table
  - `id` (uuid, PK)
  - `entity_definition_id` (fk EntityDefinition)
  - `view_type` (enum: Form, QuickEntry, Mobile)
  - `version` (int, starts at 1, incremented on layout change)
  - `created_at`, `modified_at`

- [ ] Create `FormSection` table
  - `id` (uuid, PK)
  - `form_layout_id` (fk FormLayout)
  - `label` (string)
  - `column_count` (int, default 1)
  - `collapsed` (bool, default false)
  - `sort_order` (int)

- [ ] Create `FormSectionField` table
  - `id` (uuid, PK)
  - `form_section_id` (fk FormSection)
  - `field_id` (fk FieldDefinition)
  - `column_span` (int, default 1)
  - `widget` (string, nullable — override default widget)
  - `sort_order` (int)

- [ ] EF Core models + DbContext configuration
- [ ] Migration: `AddFormLayoutTables`

### API Endpoints (per erp-form-schema-format.md spec)
- [ ] `GET /api/meta/{entity}` — data schema endpoint
  - Returns fields array from FieldDefinition
  - Includes: fieldname, label, fieldType, required, readOnly, linkEntity (for Link), childEntity/childFields (for Table), dependsOn, validation
  - Includes `version` from EntityDefinition.Version
  - Cacheable (versioned)

- [ ] `GET /api/meta/{entity}/layout/{viewType}` — UI schema endpoint
  - Returns sections array from FormLayout/FormSection/FormSectionField
  - Includes: label, columns, fields (fieldname, span, widget)
  - Includes `version` from FormLayout.Version
  - Cacheable (versioned)

### Auto-generate Default Layout
- [ ] When entity is created (in TableGenerationService or a new service), auto-generate:
  - Default FormLayout (view_type = Form)
  - Single FormSection containing all fields in FieldDefinition.SortOrder
  - This makes new entities immediately usable per metadata doc requirement

### Testing
- [ ] Extend seeding: generate default form layout for `contact` entity
- [ ] Test `GET /api/meta/contact` returns correct data schema
- [ ] Test `GET /api/meta/contact/layout/form` returns correct UI schema
- [ ] Verify version numbers present and correct

### Success Criteria
- ✓ FormLayout/FormSection/FormSectionField tables created
- ✓ Two schema endpoints return correct JSON shape (per doc)
- ✓ New entities get auto-generated default layout
- ✓ Contact entity has a working layout to test renderer against

---

## Phase 4B — Frontend: React Schema-Driven Renderer

### Project Setup
- [ ] Initialize React app (Vite + TypeScript) in `src/Hera.Web` or `web/`
- [ ] Basic routing (React Router)
- [ ] API client for `/api/meta/*` and `/api/data/*` endpoints
- [ ] Auth: login page, token storage, authenticated fetch wrapper

### Schema-Driven Form Renderer
- [ ] `useEntitySchema(entityName)` hook — fetches + caches data schema
- [ ] `useFormLayout(entityName, viewType)` hook — fetches + caches UI schema
- [ ] `<FormRenderer entity="contact" />` component:
  - Fetches both schemas
  - Renders sections in order (column_count grid)
  - Renders fields per section (column_span)
  - Field type → widget mapping (Data→text input, Select→dropdown, Date→date picker, etc.)
- [ ] Field components per FieldType:
  - Data/Text → text input
  - Int/Float/Currency → number input
  - Date/DateTime → date picker
  - Select → dropdown (options from field metadata)
  - Check → checkbox
  - Link → searchable dropdown (later: autocomplete against linked entity)
- [ ] Basic client-side validation (required fields)
- [ ] Submit handler → POST/PATCH to `/api/data/{entity}`

### List View (basic)
- [ ] `<ListView entity="contact" />` component
  - Fetches records via `/api/data/{entity}`
  - Renders as table using `InListView` fields
  - Row click → navigate to form view (edit mode)
  - "New" button → form view (create mode)

### Testing
- [ ] Run dev server, manually test:
  - Login flow
  - List contacts
  - Create new contact via form
  - Edit existing contact
  - Verify required field validation works client-side

### Success Criteria
- ✓ React app renders a form purely from schema (no hardcoded Contact-specific UI)
- ✓ Can create/edit/list contacts through the UI
- ✓ Same renderer would work for any future entity without code changes

---

## Deferred (Not Phase 4)

- `dependsOn` conditional field visibility (needs simple expression JS evaluator — Phase 5+)
- `validation` client-side expression evaluation (needs simple expression JS evaluator)
- Table/child-grid field rendering (nested arrays — complex, defer)
- Widget overrides beyond default (slider, radio, etc.)
- Permission-aware rendering (`access: write|read|hidden` field) — depends on Phase 3B
- Mobile view type — build Form view first, expand later

---

## Risk / Open Questions

1. **Widget mapping completeness** — Phase 4B only needs enough widgets to render the Contact entity (Text, Data). Expand as new field types are exercised.
2. **Version-based caching** — Implement cache-by-version now, or defer to Phase 10 optimization? Recommendation: implement basic version check now (cheap), defer sophisticated caching strategy.
3. **React app location** — new `src/Hera.Web` folder, separate from .NET solution, or separate top-level `web/` folder? Recommendation: top-level `web/` to keep frontend/backend cleanly separated.

---

## Commit Strategy

**Phase 4A commits:**
1. Add FormLayout/FormSection/FormSectionField tables + migration
2. Add MetadataController endpoints for data schema + UI schema
3. Auto-generate default layout on entity creation + seed for contact
4. Test and verify schema endpoints

**Phase 4B commits:**
1. React app scaffolding (Vite + TS + routing + auth)
2. Schema-driven FormRenderer component
3. ListView component
4. End-to-end manual test (login → list → create → edit)
