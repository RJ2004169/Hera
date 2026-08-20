import { useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { api } from "../api/client";
import type { AdminEntitySummary, AdminModule } from "./types";

/**
 * Every entity in the system, including child tables — which the main navigation hides,
 * because they are edited inside their parent but still have to be administered.
 */
export function EntityListPage() {
  const navigate = useNavigate();
  const [entities, setEntities] = useState<AdminEntitySummary[]>([]);
  const [modules, setModules] = useState<AdminModule[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);

  async function load() {
    const [entityList, moduleList] = await Promise.all([
      api.get<{ entities: AdminEntitySummary[] }>("/api/admin/entities"),
      api.get<{ modules: AdminModule[] }>("/api/admin/modules"),
    ]);
    setEntities(entityList.entities);
    setModules(moduleList.modules);
  }

  useEffect(() => {
    let cancelled = false;
    load()
      .catch((err) => {
        if (!cancelled) setError(err.message ?? "Could not load entities");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
    // Runs once; `load` is stable enough for a mount-time fetch.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  if (loading) return <div className="loading">Loading…</div>;
  if (error) return <div className="error">{error}</div>;

  return (
    <div className="admin-page">
      <div className="admin-header">
        <h2>Entities</h2>
        <button onClick={() => setCreating(true)} disabled={creating}>
          + New Entity
        </button>
      </div>

      {creating && (
        <NewEntityForm
          modules={modules}
          onCancel={() => setCreating(false)}
          onCreated={async (name) => {
            setCreating(false);
            await load();
            navigate(`/admin/entities/${name}`);
          }}
        />
      )}

      <table className="admin-table">
        <thead>
          <tr>
            <th>Label</th>
            <th>Name</th>
            <th>Module</th>
            <th>Fields</th>
            <th>Kind</th>
            <th>Version</th>
          </tr>
        </thead>
        <tbody>
          {entities.map((entity) => (
            <tr key={entity.name} onClick={() => navigate(`/admin/entities/${entity.name}`)}>
              <td>{entity.label}</td>
              <td><code>{entity.name}</code></td>
              <td>{entity.module ?? "—"}</td>
              <td>{entity.fieldCount}</td>
              <td>
                <span className="tag-row">
                  {entity.isChildTable && <span className="tag">child</span>}
                  {entity.isSubmittable && <span className="tag">submittable</span>}
                  {entity.isCustom && <span className="tag tag-custom">custom</span>}
                </span>
              </td>
              <td>{entity.version}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function NewEntityForm({
  modules,
  onCancel,
  onCreated,
}: {
  modules: AdminModule[];
  onCancel: () => void;
  onCreated: (name: string) => void;
}) {
  const [name, setName] = useState("");
  const [label, setLabel] = useState("");
  const [moduleId, setModuleId] = useState(modules[0]?.id ?? "");
  const [isSubmittable, setIsSubmittable] = useState(false);
  const [isChildTable, setIsChildTable] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      await api.post("/api/admin/entities", {
        name,
        label,
        moduleId,
        isSubmittable,
        isChildTable,
      });
      onCreated(name);
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not create entity");
    } finally {
      setSaving(false);
    }
  }

  return (
    <form className="admin-panel" onSubmit={submit}>
      <h3>New Entity</h3>
      {error && <div className="error">{error}</div>}

      <div className="admin-form-grid">
        <label>
          Name
          <input
            value={name}
            onChange={(e) => setName(e.target.value.toLowerCase())}
            placeholder="sales_order"
            required
          />
          <span className="hint">
            Becomes the table name. Lowercase letters, digits, and underscores.
          </span>
        </label>

        <label>
          Label
          <input
            value={label}
            onChange={(e) => setLabel(e.target.value)}
            placeholder="Sales Order"
            required
          />
        </label>

        <label>
          Module
          <select value={moduleId} onChange={(e) => setModuleId(e.target.value)} required>
            {modules.map((m) => (
              <option key={m.id} value={m.id}>
                {m.label}
              </option>
            ))}
          </select>
        </label>
      </div>

      <div className="admin-checkboxes">
        <label className="inline">
          <input
            type="checkbox"
            checked={isSubmittable}
            onChange={(e) => setIsSubmittable(e.target.checked)}
          />
          Submittable
          <span className="hint">
            Gains a Draft → Submitted → Cancelled lifecycle. Submitted records become
            read-only.
          </span>
        </label>

        <label className="inline">
          <input
            type="checkbox"
            checked={isChildTable}
            onChange={(e) => setIsChildTable(e.target.checked)}
          />
          Child table
          <span className="hint">
            Rows belong to a parent record and are edited inside its form, not on their own.
          </span>
        </label>
      </div>

      <div className="admin-actions">
        <button type="submit" disabled={saving}>
          {saving ? "Creating…" : "Create"}
        </button>
        <button type="button" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}
