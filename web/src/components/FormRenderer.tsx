import { useCallback, useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useEntitySchema, useFormLayout } from "../schema/useEntitySchema";
import { isVisible, validateAll, validateField } from "../schema/validate";
import { FieldInput } from "./FieldInput";
import { ChildTableGrid } from "./ChildTableGrid";
import { WorkflowBar } from "./WorkflowBar";
import { api } from "../api/client";
import type { RecordData, TransitionsResponse } from "../schema/types";

interface FormRendererProps {
  entity: string;
  recordId?: string;
}

export function FormRenderer({ entity, recordId }: FormRendererProps) {
  const navigate = useNavigate();
  const { schema, loading: schemaLoading, error: schemaError } = useEntitySchema(entity);
  const { layout, loading: layoutLoading, error: layoutError } = useFormLayout(entity, "Form");

  const [values, setValues] = useState<Record<string, unknown>>({});
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [touched, setTouched] = useState<Record<string, boolean>>({});
  const [recordLoading, setRecordLoading] = useState(!!recordId);
  const [saving, setSaving] = useState(false);
  const [submitError, setSubmitError] = useState<string | null>(null);
  // Null until the workflow bar reports in; an entity without a lifecycle stays editable.
  const [locked, setLocked] = useState(false);
  // The record version as loaded. Sent back on save so a concurrent edit is refused rather
  // than silently overwritten.
  const [loadedVersion, setLoadedVersion] = useState<string | null>(null);

  const isEditMode = !!recordId;

  useEffect(() => {
    if (!recordId) return;
    setRecordLoading(true);
    api
      .get<{ entity: string; record: RecordData }>(`/api/v1/data/${entity}/${recordId}`)
      .then((res) => {
        setValues(res.record);
        setLoadedVersion(
          typeof res.record.modified_at === "string" ? res.record.modified_at : null
        );
      })
      .finally(() => setRecordLoading(false));
  }, [entity, recordId]);

  // Every hook must run on every render, so this sits above the early returns below. When it
  // lived under them the first render bailed out while loading and the second ran one hook
  // more, which React treats as a fatal error — it tore down the whole app, not just this
  // form, and only a full page reload brought it back.
  const handleWorkflowState = useCallback((info: TransitionsResponse) => {
    setLocked(!info.editable);
  }, []);

  if (schemaLoading || layoutLoading || recordLoading) {
    return <div className="loading">Loading form…</div>;
  }

  if (schemaError || layoutError) {
    return <div className="error">Error: {schemaError ?? layoutError}</div>;
  }

  if (!schema || !layout) {
    return <div className="error">No schema or layout found for "{entity}"</div>;
  }

  const activeSchema = schema;
  const fieldsByName = Object.fromEntries(activeSchema.fields.map((f) => [f.fieldname, f]));

  function handleChange(fieldname: string, value: unknown) {
    setValues((prev) => ({ ...prev, [fieldname]: value }));

    // Once a field has been interacted with, re-validate as the user types so
    // a visible error clears the moment it is fixed.
    if (touched[fieldname]) {
      const field = fieldsByName[fieldname];
      const next = { ...values, [fieldname]: value };
      const message = field ? validateField(field, value, next) : null;
      setFieldErrors((prev) => {
        const next = { ...prev };
        if (message) next[fieldname] = message;
        else delete next[fieldname];
        return next;
      });
    }
  }

  function handleBlur(fieldname: string) {
    setTouched((prev) => ({ ...prev, [fieldname]: true }));
    const field = fieldsByName[fieldname];
    const message = field ? validateField(field, values[fieldname], values) : null;
    setFieldErrors((prev) => {
      const next = { ...prev };
      if (message) next[fieldname] = message;
      else delete next[fieldname];
      return next;
    });
  }

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSubmitError(null);

    const errors = validateAll(activeSchema.fields, values);
    setFieldErrors(errors);
    if (Object.keys(errors).length > 0) {
      // Mark everything touched so all inline errors become visible at once.
      setTouched(Object.fromEntries(activeSchema.fields.map((f) => [f.fieldname, true])));
      return;
    }

    setSaving(true);
    try {
      // Clear any field the rules currently hide, so a value entered before a condition
      // flipped is not silently saved along with the rest.
      const payload = { ...values };
      for (const field of activeSchema.fields) {
        if (!isVisible(field, values)) {
          payload[field.fieldname] = null;
        }
      }

      if (isEditMode) {
        await api.patch(`/api/v1/data/${entity}/${recordId}`, payload, loadedVersion);
      } else {
        await api.post(`/api/v1/data/${entity}`, payload);
      }
      navigate(`/${entity}`);
    } catch (err) {
      setSubmitError(
        err instanceof Error ? err.message : "Save failed"
      );
    } finally {
      setSaving(false);
    }
  }

  const errorCount = Object.keys(fieldErrors).length;

  return (
    <form className="form-renderer" onSubmit={handleSubmit} noValidate>
      <h2>
        {isEditMode ? "Edit" : "New"} {activeSchema.label}
      </h2>

      {isEditMode && recordId && (
        <WorkflowBar
          entity={entity}
          recordId={recordId}
          onStateChange={handleWorkflowState}
          onAmended={(newId) => navigate(`/${entity}/${newId}`)}
        />
      )}

      {locked && (
        <div className="form-locked">
          This record is no longer a draft, so it cannot be edited. Cancel it and amend to
          make a correction.
        </div>
      )}

      {errorCount > 0 && (
        <div className="validation-errors" role="alert">
          Please correct {errorCount} field{errorCount > 1 ? "s" : ""} below.
        </div>
      )}

      {submitError && <div className="error">{submitError}</div>}

      {layout.sections.map((section) => (
        <fieldset key={section.label} className="form-section">
          <legend>{section.label}</legend>
          <div
            className="form-section-grid"
            style={{ gridTemplateColumns: `repeat(${section.columns}, 1fr)` }}
          >
            {section.fields.map((sf) => {
              const field = fieldsByName[sf.fieldname];
              // A field the caller cannot read is absent from the schema entirely, so a
              // layout can reference one that is not here. Skipping is the right response.
              if (!field) return null;

              // Conditional visibility, evaluated from the tree the server sent. Instant,
              // with no round trip and no second parser.
              if (!isVisible(field, values)) return null;

              const error = fieldErrors[sf.fieldname];
              const readOnly = field.readOnly || field.access === "read";

              // A child table is a grid, so it takes the full width of its section
              // regardless of the span the layout gives it.
              if (field.fieldType === "Table") {
                return (
                  <div key={sf.fieldname} className="form-field form-field-wide">
                    <label>{field.label}</label>
                    <ChildTableGrid
                      field={field}
                      rows={asRows(values[sf.fieldname])}
                      disabled={readOnly || locked}
                      onChange={(rows) => handleChange(sf.fieldname, rows)}
                    />
                  </div>
                );
              }

              return (
                <div
                  key={sf.fieldname}
                  className={`form-field${error ? " has-error" : ""}`}
                  style={{ gridColumn: `span ${sf.span}` }}
                  onBlur={() => handleBlur(sf.fieldname)}
                >
                  <label>
                    {field.label}
                    {field.required && <span className="required">*</span>}
                  </label>
                  <FieldInput
                    field={{ ...field, readOnly: readOnly || locked }}
                    value={values[sf.fieldname]}
                    onChange={(v) => handleChange(sf.fieldname, v)}
                  />
                  {error && <span className="field-error">{error}</span>}
                </div>
              );
            })}
          </div>
        </fieldset>
      ))}

      <div className="form-actions">
        {!locked && (
          <button type="submit" disabled={saving}>
            {saving ? "Saving…" : "Save"}
          </button>
        )}
        <button type="button" onClick={() => navigate(`/${entity}`)}>
          {locked ? "Back" : "Cancel"}
        </button>
      </div>
    </form>
  );
}

/** Child rows arrive as an array from the API and as undefined on a new record. */
function asRows(value: unknown): Record<string, unknown>[] {
  return Array.isArray(value) ? (value as Record<string, unknown>[]) : [];
}
