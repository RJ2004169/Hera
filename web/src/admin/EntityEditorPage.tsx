import { useCallback, useEffect, useState } from "react";
import { Link, useParams } from "react-router-dom";
import { api } from "../api/client";
import type { AdminEntityDetail, AdminEntitySummary, AdminField, FieldTypeInfo } from "./types";
import type { FieldType } from "../schema/types";

/**
 * Edits what an entity is: its fields and their rules.
 *
 * Fields added here are JSONB-backed, which is why adding one is instant and needs no
 * migration. That also means a Column-backed field — one that came from a built-in
 * definition — cannot be dropped from this screen; the server reports it and the row is
 * shown without a remove action rather than offering something that will be refused.
 */
export function EntityEditorPage() {
  const { entity } = useParams<{ entity: string }>();
  const [detail, setDetail] = useState<AdminEntityDetail | null>(null);
  const [fieldTypes, setFieldTypes] = useState<FieldTypeInfo[]>([]);
  const [entities, setEntities] = useState<AdminEntitySummary[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const [editing, setEditing] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!entity) return;
    const [detailRes, typesRes, entitiesRes] = await Promise.all([
      api.get<AdminEntityDetail>(`/api/admin/entities/${entity}`),
      api.get<{ fieldTypes: FieldTypeInfo[] }>("/api/admin/field-types"),
      api.get<{ entities: AdminEntitySummary[] }>("/api/admin/entities"),
    ]);
    setDetail(detailRes);
    setFieldTypes(typesRes.fieldTypes);
    setEntities(entitiesRes.entities);
  }, [entity]);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    load()
      .catch((err) => {
        if (!cancelled) setError(err.message ?? "Could not load entity");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [load]);

  async function removeField(fieldName: string) {
    if (!entity) return;
    setError(null);
    try {
      await api.delete(`/api/admin/entities/${entity}/fields/${fieldName}`);
      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not remove field");
    }
  }

  if (loading) return <div className="loading">Loading…</div>;
  if (error && !detail) return <div className="error">{error}</div>;
  if (!detail || !entity) return <div className="error">Entity not found.</div>;

  return (
    <div className="admin-page">
      <div className="admin-header">
        <div>
          <Link to="/admin/entities" className="back-link">
            ← Entities
          </Link>
          <h2>{detail.label}</h2>
          <p className="admin-subtitle">
            <code>{detail.name}</code> · table <code>{detail.tableName}</code> · schema
            version {detail.version}
            {detail.isSubmittable && " · submittable"}
            {detail.isChildTable && " · child table"}
          </p>
        </div>
        <div className="admin-header-actions">
          {!detail.isChildTable && (
            <Link to={`/${detail.name}`} className="secondary-link">
              View records
            </Link>
          )}
          <button onClick={() => setAdding(true)} disabled={adding}>
            + Add Field
          </button>
        </div>
      </div>

      {error && <div className="error">{error}</div>}

      {adding && (
        <FieldForm
          entity={entity}
          fieldTypes={fieldTypes}
          entities={entities}
          onCancel={() => setAdding(false)}
          onSaved={async () => {
            setAdding(false);
            await load();
          }}
        />
      )}

      <table className="admin-table">
        <thead>
          <tr>
            <th>Label</th>
            <th>Name</th>
            <th>Type</th>
            <th>Storage</th>
            <th>Flags</th>
            <th>Rules</th>
            <th />
          </tr>
        </thead>
        <tbody>
          {detail.fields.map((field) => (
            <>
              <tr key={field.fieldName}>
                <td>{field.label}</td>
                <td><code>{field.fieldName}</code></td>
                <td>
                  {field.fieldType}
                  {field.options && <span className="target"> → {field.options}</span>}
                </td>
                <td>
                  <span className={field.storageMode === "Column" ? "tag" : "tag tag-jsonb"}>
                    {field.storageMode === "Column" ? "column" : "jsonb"}
                  </span>
                </td>
                <td>
                  <span className="tag-row">
                    {field.isRequired && <span className="tag">required</span>}
                    {field.isUnique && <span className="tag">unique</span>}
                    {field.inListView && <span className="tag">in list</span>}
                  </span>
                </td>
                <td className="rules-cell">
                  {field.validationExpression && (
                    <div><code>{field.validationExpression}</code></div>
                  )}
                  {field.dependsOn && (
                    <div className="hint">shown when <code>{field.dependsOn}</code></div>
                  )}
                </td>
                <td className="row-actions">
                  <button
                    type="button"
                    onClick={() =>
                      setEditing(editing === field.fieldName ? null : field.fieldName)
                    }
                  >
                    Edit
                  </button>
                  {field.canRemove ? (
                    <button
                      type="button"
                      className="danger"
                      onClick={() => removeField(field.fieldName)}
                    >
                      Remove
                    </button>
                  ) : (
                    <span
                      className="hint"
                      title="Stored as a real column. Dropping it needs a reviewed migration."
                    >
                      locked
                    </span>
                  )}
                </td>
              </tr>
              {editing === field.fieldName && (
                <tr key={`${field.fieldName}-edit`}>
                  <td colSpan={7}>
                    <FieldForm
                      entity={entity}
                      existing={field}
                      fieldTypes={fieldTypes}
                      entities={entities}
                      onCancel={() => setEditing(null)}
                      onSaved={async () => {
                        setEditing(null);
                        await load();
                      }}
                    />
                  </td>
                </tr>
              )}
            </>
          ))}
        </tbody>
      </table>

      {detail.fields.length === 0 && (
        <p className="admin-empty">No fields yet. Add one to make this entity usable.</p>
      )}
    </div>
  );
}

function FieldForm({
  entity,
  existing,
  fieldTypes,
  entities,
  onCancel,
  onSaved,
}: {
  entity: string;
  existing?: AdminField;
  fieldTypes: FieldTypeInfo[];
  entities: AdminEntitySummary[];
  onCancel: () => void;
  onSaved: () => void;
}) {
  const isEdit = !!existing;

  const [fieldName, setFieldName] = useState(existing?.fieldName ?? "");
  const [label, setLabel] = useState(existing?.label ?? "");
  const [fieldType, setFieldType] = useState<FieldType>(existing?.fieldType ?? "Data");
  const [target, setTarget] = useState(existing?.options ?? "");
  const [isRequired, setIsRequired] = useState(existing?.isRequired ?? false);
  const [inListView, setInListView] = useState(existing?.inListView ?? false);
  const [validation, setValidation] = useState(existing?.validationExpression ?? "");
  const [dependsOn, setDependsOn] = useState(existing?.dependsOn ?? "");
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const typeInfo = fieldTypes.find((t) => t.name === fieldType);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      if (isEdit) {
        // Name, type, and storage are fixed once created: changing them would mean
        // rewriting data that already exists.
        await api.patch(`/api/admin/entities/${entity}/fields/${existing!.fieldName}`, {
          label,
          isRequired,
          inListView,
          validationExpression: validation,
          dependsOn,
        });
      } else {
        await api.post(`/api/admin/entities/${entity}/fields`, {
          fieldName,
          label,
          fieldType,
          isRequired,
          inListView,
          options: typeInfo?.requiresTarget || typeInfo?.requiresChoices ? target : null,
          validationExpression: validation || null,
          dependsOn: dependsOn || null,
        });
      }
      onSaved();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Could not save field");
    } finally {
      setSaving(false);
    }
  }

  return (
    <form className="admin-panel" onSubmit={submit}>
      <h3>{isEdit ? `Edit ${existing!.fieldName}` : "Add Field"}</h3>
      {error && <div className="error">{error}</div>}

      <div className="admin-form-grid">
        <label>
          Name
          <input
            value={fieldName}
            onChange={(e) => setFieldName(e.target.value.toLowerCase())}
            placeholder="delivery_date"
            disabled={isEdit}
            required
          />
          {isEdit && <span className="hint">A field's name cannot change once created.</span>}
        </label>

        <label>
          Label
          <input value={label} onChange={(e) => setLabel(e.target.value)} required />
        </label>

        <label>
          Type
          <select
            value={fieldType}
            onChange={(e) => setFieldType(e.target.value as FieldType)}
            disabled={isEdit}
          >
            {fieldTypes.map((t) => (
              <option key={t.name} value={t.name}>
                {t.name}
              </option>
            ))}
          </select>
          {isEdit && <span className="hint">Changing a type would mean rewriting stored data.</span>}
        </label>

        {!isEdit && typeInfo?.requiresTarget && (
          <label>
            Target entity
            <select value={target} onChange={(e) => setTarget(e.target.value)} required>
              <option value="">-- Select --</option>
              {entities
                .filter((e) => (fieldType === "Table" ? e.isChildTable : !e.isChildTable))
                .map((e) => (
                  <option key={e.name} value={e.name}>
                    {e.label}
                  </option>
                ))}
            </select>
            <span className="hint">
              {fieldType === "Table"
                ? "The child entity whose rows this field holds."
                : "The entity this field points at."}
            </span>
          </label>
        )}

        {!isEdit && typeInfo?.requiresChoices && (
          <label>
            Choices
            <input
              value={target}
              onChange={(e) => setTarget(e.target.value)}
              placeholder="Low, Medium, High"
              required
            />
            <span className="hint">Comma-separated.</span>
          </label>
        )}
      </div>

      <div className="admin-checkboxes">
        <label className="inline">
          <input
            type="checkbox"
            checked={isRequired}
            onChange={(e) => setIsRequired(e.target.checked)}
          />
          Required
        </label>
        <label className="inline">
          <input
            type="checkbox"
            checked={inListView}
            onChange={(e) => setInListView(e.target.checked)}
          />
          Show in list view
        </label>
      </div>

      <div className="admin-form-grid">
        <label>
          Validation rule
          <input
            value={validation}
            onChange={(e) => setValidation(e.target.value)}
            placeholder="rating >= 1 and rating <= 5"
          />
          <span className="hint">
            Checked when you save this field, and enforced on every write.
          </span>
        </label>

        <label>
          Show only when
          <input
            value={dependsOn}
            onChange={(e) => setDependsOn(e.target.value)}
            placeholder="discount_pct > 0"
          />
          <span className="hint">Leave blank to always show.</span>
        </label>
      </div>

      <div className="admin-actions">
        <button type="submit" disabled={saving}>
          {saving ? "Saving…" : isEdit ? "Save" : "Add Field"}
        </button>
        <button type="button" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}
