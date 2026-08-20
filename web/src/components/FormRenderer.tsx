import { useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useEntitySchema, useFormLayout } from "../schema/useEntitySchema";
import { FieldInput } from "./FieldInput";
import { api } from "../api/client";
import type { RecordData } from "../schema/types";

interface FormRendererProps {
  entity: string;
  recordId?: string;
}

export function FormRenderer({ entity, recordId }: FormRendererProps) {
  const navigate = useNavigate();
  const { schema, loading: schemaLoading, error: schemaError } = useEntitySchema(entity);
  const { layout, loading: layoutLoading, error: layoutError } = useFormLayout(entity, "Form");

  const [values, setValues] = useState<Record<string, unknown>>({});
  const [recordLoading, setRecordLoading] = useState(!!recordId);
  const [saving, setSaving] = useState(false);
  const [validationErrors, setValidationErrors] = useState<string[]>([]);
  const [submitError, setSubmitError] = useState<string | null>(null);

  const isEditMode = !!recordId;

  useEffect(() => {
    if (!recordId) return;
    setRecordLoading(true);
    api
      .get<{ entity: string; record: RecordData }>(`/api/v1/data/${entity}/${recordId}`)
      .then((res) => setValues(res.record))
      .finally(() => setRecordLoading(false));
  }, [entity, recordId]);

  if (schemaLoading || layoutLoading || recordLoading) {
    return <div className="loading">Loading form…</div>;
  }

  if (schemaError || layoutError) {
    return <div className="error">Error: {schemaError ?? layoutError}</div>;
  }

  if (!schema || !layout) {
    return <div className="error">No schema or layout found for "{entity}"</div>;
  }

  const fieldsByName = Object.fromEntries(schema.fields.map((f) => [f.fieldname, f]));

  function handleChange(fieldname: string, value: unknown) {
    setValues((prev) => ({ ...prev, [fieldname]: value }));
  }

  function validate(): string[] {
    const errors: string[] = [];
    for (const field of schema!.fields) {
      if (field.required && field.fieldType !== "Check") {
        const v = values[field.fieldname];
        if (v === undefined || v === null || v === "") {
          errors.push(`${field.label} is required`);
        }
      }
    }
    return errors;
  }

  async function handleSubmit(e: React.FormEvent) {
    e.preventDefault();
    setSubmitError(null);
    const errors = validate();
    setValidationErrors(errors);
    if (errors.length > 0) return;

    setSaving(true);
    try {
      if (isEditMode) {
        await api.patch(`/api/v1/data/${entity}/${recordId}`, values);
      } else {
        await api.post(`/api/v1/data/${entity}`, values);
      }
      navigate(`/${entity}`);
    } catch (err) {
      setSubmitError(err instanceof Error ? err.message : "Save failed");
    } finally {
      setSaving(false);
    }
  }

  return (
    <form className="form-renderer" onSubmit={handleSubmit}>
      <h2>
        {isEditMode ? "Edit" : "New"} {schema.label}
      </h2>

      {validationErrors.length > 0 && (
        <div className="validation-errors">
          {validationErrors.map((err) => (
            <div key={err}>{err}</div>
          ))}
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
              if (!field) return null;
              return (
                <div
                  key={sf.fieldname}
                  className="form-field"
                  style={{ gridColumn: `span ${sf.span}` }}
                >
                  <label>
                    {field.label}
                    {field.required && <span className="required">*</span>}
                  </label>
                  <FieldInput
                    field={field}
                    value={values[sf.fieldname]}
                    onChange={(v) => handleChange(sf.fieldname, v)}
                  />
                </div>
              );
            })}
          </div>
        </fieldset>
      ))}

      <div className="form-actions">
        <button type="submit" disabled={saving}>
          {saving ? "Saving…" : "Save"}
        </button>
        <button type="button" onClick={() => navigate(`/${entity}`)}>
          Cancel
        </button>
      </div>
    </form>
  );
}
