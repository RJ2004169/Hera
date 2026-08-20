# Phase 3 — Permission Layer (Foundation & Advanced)

## Phase 3A — Foundation (This Sprint)
**Goal:** Entity-level permission enforcement in CRUD API

### Database Schema
- [ ] Create `PermissionRule` table
  - `id` (uuid, PK)
  - `role_id` (fk Role)
  - `entity_id` (fk EntityDefinition) — null = all entities
  - `permission_type` (enum: Read, Write, Create, Delete, Submit)
  - `grant_level` (enum: None, Own, All) — granularity for row-level later
  - `created_at`, `modified_at`
  - Unique constraint: (role_id, entity_id, permission_type)
  
- [ ] Create EF Core models: `PermissionRule` domain class
- [ ] Create migration: `20260820_AddPermissionRules`
- [ ] Entity configurations for `PermissionRule` in DbContext

### Service Layer
- [ ] Create `PermissionService` class
  - Method: `CanRead(userId, entityName)` → bool
  - Method: `CanWrite(userId, entityName)` → bool
  - Method: `CanCreate(userId, entityName)` → bool
  - Method: `CanDelete(userId, entityName)` → bool
  - Method: `CanSubmit(userId, entityName)` → bool
  - Helper: `GetUserRoles(userId)` → List<Role>
  - Helper: `CheckPermission(userId, entityName, permissionType)` → bool
  
- [ ] Logic: Default-deny (no permission = blocked)
- [ ] Logic: Union across roles (user has perm if ANY role grants it)
- [ ] Logic: Check entity-level permissions only (no field/row yet)

### CRUD API Integration
- [ ] Extract user ID from JWT token (extend AuthController pattern)
- [ ] Add `[Authorize]` to DataController endpoints (use OpenIddict auth)
- [ ] Add permission checks in DataController:
  - `GET /api/v1/data/{entity}` → requires CanRead
  - `GET /api/v1/data/{entity}/{id}` → requires CanRead
  - `POST /api/v1/data/{entity}` → requires CanCreate
  - `PATCH /api/v1/data/{entity}/{id}` → requires CanWrite
  - `DELETE /api/v1/data/{entity}/{id}` → requires CanDelete
  
- [ ] Return 403 Forbidden if permission denied (not 401)

### Seeding & Testing
- [ ] Extend seeding in Program.cs:
  - Create test roles: Admin (all perms), User (Read/Create on contact only), Guest (Read only)
  - Create test users: admin@hera.local (Admin), user@hera.local (User), guest@hera.local (Guest)
  - Assign users to roles via UserRole
  - Seed `PermissionRule` records for each role
  
- [ ] Manual test:
  - Login as `guest@hera.local` → try POST (should 403)
  - Login as `user@hera.local` → try DELETE contact (should 403)
  - Login as `admin@hera.local` → all ops succeed

### Success Criteria
- ✓ PermissionRule table created with proper constraints
- ✓ PermissionService passes permission checks
- ✓ CRUD API returns 403 for unauthorized operations
- ✓ Seeded roles/permissions work as expected
- ✓ All 5 permission types (Read/Write/Create/Delete/Submit) gated

---

## Phase 3B — Advanced (Deferred to After Phase 4)
**Goal:** Field-level + row-level + caching. Integrated after form schema exists.

### Field-Level Permissions
- [ ] Add to `PermissionRule`:
  - `field_name` (nullable, null = all fields on entity)
  - Field-level perms never grant beyond entity-level (intersection, not union)
  
- [ ] Update SELECT query builder:
  - Filter columns based on user's field-level grants
  - Hide unauthorized fields from response (don't return null, omit entirely)
  
- [ ] Update validation:
  - Reject PATCH/POST if payload contains field user can't write
  
### Row-Level Permissions (SQL WHERE)
- [ ] Add to `PermissionRule`:
  - `condition_expression` (nullable, string)
  - E.g., `owner_id == current_user` compiles to SQL `WHERE owner_id = @userId`
  
- [ ] Create `ExpressionCompiler` for SQL WHERE:
  - Input: expression string + EntityDefinition + userId
  - Output: SQL WHERE fragment + parameters
  - Use ExpressionGrammar parser (Phase 2)
  - Context vars: `current_user`, `current_role`
  
- [ ] Update QueryBuilder:
  - Inject permission WHERE into all SELECT/UPDATE/DELETE queries
  - AND with existing filter param
  
- [ ] Add `CanReadRow(userId, entityName, recordId)` to PermissionService
  - Query row, apply expression, check predicate

### Security Caching (security_version)
- [ ] Add `security_version` counter to User/Role/PermissionRule
  - Incremented on any permission change
  - Used as cache key
  
- [ ] Implement IMemoryCache in PermissionService:
  - Cache key: `user:{userId}:v{security_version}` → Set<(entity, perm_type)>
  - Cache TTL: 5 minutes
  - Invalidate on seed/update
  
- [ ] Add endpoint: `POST /api/meta/invalidate-cache` for admin

### Bulk Batching
- [ ] Optimize permission checks for bulk operations
  - If creating 100 records, check permission once, not 100x
  - Use transaction + single permission check

### Success Criteria
- ✓ Field-level perms hide/block unauthorized columns
- ✓ Row-level predicates filter results per user
- ✓ Caching working, cache invalidation on permission changes
- ✓ No N+1 queries in bulk operations

---

## Risk / Open Questions

1. **Expression compilation to SQL** — Phase 3B needs careful handling
   - Handle injection-safe parameterization
   - Support `current_user` and `current_role` context
   - Consider: should row-level rules support nested field comparisons (e.g., `owner.department_id == user.department_id`)?

2. **Caching invalidation** — If permission changes during a request, cache might be stale
   - Mitigated by short TTL (5 min) + manual invalidation endpoint

3. **Soft vs hard constraints** — Should unauthorized field access return 403 or just omit the field?
   - Decision: Omit field (soft), return 403 only on explicit write attempt (hard)

---

## Commit Strategy

**Phase 3A commits:**
1. Add PermissionRule table + migration
2. Create PermissionService + entity-level checks
3. Integrate permission checks into DataController
4. Seed test roles/permissions + manual testing

**Phase 3B commits (later):**
1. Add field-level permissions to schema + queries
2. Add row-level permissions + expression compiler
3. Add security_version caching
4. Test bulk operations
