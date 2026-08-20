import { useCallback, useEffect, useState } from "react";
import { api } from "../api/client";
import { PERMISSIONS } from "./types";
import type { AdminEntitySummary, AdminRole, Grant } from "./types";

/**
 * Grants and revocations, per role.
 *
 * Shown as a list of grants rather than a checkbox matrix because the model is grant-only:
 * a rule either exists or it does not, and there is no "denied" state to render. A matrix
 * of empty boxes would suggest deny rules exist, which they deliberately do not.
 *
 * Changes take effect immediately — each one bumps the security version, which strands
 * every cached permission decision.
 */
export function PermissionsPage() {
  const [roles, setRoles] = useState<AdminRole[]>([]);
  const [entities, setEntities] = useState<AdminEntitySummary[]>([]);
  const [grants, setGrants] = useState<Grant[]>([]);
  const [selectedRole, setSelectedRole] = useState<string>("");
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const loadGrants = useCallback(async (roleId: string) => {
    const res = await api.get<{ grants: Grant[] }>(
      roleId ? `/api/admin/permissions?roleId=${roleId}` : "/api/admin/permissions"
    );
    setGrants(res.grants);
  }, []);

  useEffect(() => {
    let cancelled = false;
    Promise.all([
      api.get<{ roles: AdminRole[] }>("/api/admin/roles"),
      api.get<{ entities: AdminEntitySummary[] }>("/api/admin/entities"),
    ])
      .then(async ([roleRes, entityRes]) => {
        if (cancelled) return;
        setRoles(roleRes.roles);
        setEntities(entityRes.entities);
        const first = roleRes.roles[0]?.id ?? "";
        setSelectedRole(first);
        await loadGrants(first);
      })
      .catch((err) => {
        if (!cancelled) setError(err.message ?? "Could not load permissions");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [loadGrants]);

  async function changeRole(roleId: string) {
    setSelectedRole(roleId);
    setError(null);
    try {
      await loadGrants(roleId);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not load grants");
    }
  }

  async function revoke(id: string) {
    setError(null);
    try {
      await api.delete(`/api/admin/permissions/${id}`);
      await loadGrants(selectedRole);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not revoke");
    }
  }

  if (loading) return <div className="loading">Loading…</div>;

  return (
    <div className="admin-page">
      <div className="admin-header">
        <h2>Permissions</h2>
        <label className="inline-select">
          Role
          <select value={selectedRole} onChange={(e) => changeRole(e.target.value)}>
            {roles.map((role) => (
              <option key={role.id} value={role.id}>
                {role.name}
              </option>
            ))}
          </select>
        </label>
      </div>

      {error && <div className="error">{error}</div>}

      <GrantForm
        roleId={selectedRole}
        entities={entities}
        onGranted={() => loadGrants(selectedRole)}
        onError={setError}
      />

      <table className="admin-table">
        <thead>
          <tr>
            <th>Permission</th>
            <th>Entity</th>
            <th>Field</th>
            <th>Row condition</th>
            <th />
          </tr>
        </thead>
        <tbody>
          {grants.map((grant) => (
            <tr key={grant.id}>
              <td>{grant.permission}</td>
              <td>{grant.entity ?? <em>all entities</em>}</td>
              <td>{grant.field ?? <span className="hint">all fields</span>}</td>
              <td>{grant.condition ? <code>{grant.condition}</code> : <span className="hint">all rows</span>}</td>
              <td className="row-actions">
                <button type="button" className="danger" onClick={() => revoke(grant.id)}>
                  Revoke
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>

      {grants.length === 0 && (
        <p className="admin-empty">
          This role has no grants, so it can do nothing. Access is default-deny.
        </p>
      )}
    </div>
  );
}

function GrantForm({
  roleId,
  entities,
  onGranted,
  onError,
}: {
  roleId: string;
  entities: AdminEntitySummary[];
  onGranted: () => void;
  onError: (message: string | null) => void;
}) {
  const [permission, setPermission] = useState<string>("Read");
  const [entity, setEntity] = useState<string>("");
  const [fieldName, setFieldName] = useState("");
  const [condition, setCondition] = useState("");
  const [saving, setSaving] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    onError(null);
    try {
      await api.post("/api/admin/permissions", {
        roleId,
        entity: entity || null,
        permission,
        fieldName: fieldName || null,
        conditionExpression: condition || null,
      });
      setFieldName("");
      setCondition("");
      onGranted();
    } catch (err) {
      onError(err instanceof Error ? err.message : "Could not grant");
    } finally {
      setSaving(false);
    }
  }

  return (
    <form className="admin-panel" onSubmit={submit}>
      <h3>Grant a permission</h3>

      <div className="admin-form-grid">
        <label>
          Permission
          <select value={permission} onChange={(e) => setPermission(e.target.value)}>
            {PERMISSIONS.map((p) => (
              <option key={p} value={p}>
                {p}
              </option>
            ))}
          </select>
        </label>

        <label>
          Entity
          <select value={entity} onChange={(e) => setEntity(e.target.value)}>
            <option value="">All entities</option>
            {entities.map((e) => (
              <option key={e.name} value={e.name}>
                {e.label}
              </option>
            ))}
          </select>
          <span className="hint">
            Administer across all entities is also what allows creating new ones.
          </span>
        </label>

        <label>
          Field (optional)
          <input
            value={fieldName}
            onChange={(e) => setFieldName(e.target.value)}
            placeholder="leave blank for all fields"
            disabled={!entity}
          />
          <span className="hint">
            Naming any field narrows this role to only the fields it names.
          </span>
        </label>

        <label>
          Row condition (optional)
          <input
            value={condition}
            onChange={(e) => setCondition(e.target.value)}
            placeholder="owner == current_user"
            disabled={!!fieldName}
          />
          <span className="hint">Compiled to a SQL filter. Blank means all rows.</span>
        </label>
      </div>

      <div className="admin-actions">
        <button type="submit" disabled={saving || !roleId}>
          {saving ? "Granting…" : "Grant"}
        </button>
      </div>
    </form>
  );
}
