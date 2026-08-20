import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { DataSchema, ListResponse, RecordData } from "../schema/types";

interface LinkInputProps {
  linkEntity: string;
  value: unknown;
  disabled?: boolean;
  onChange: (value: unknown) => void;
}

/**
 * Picks a record from another entity.
 *
 * Loads a page of candidates and labels each one from the target entity's list-view
 * fields, because nothing in the metadata says which field is a record's display name.
 * That is a real gap: a `DisplayField` on EntityDefinition would remove the guess, and
 * this becomes a typeahead rather than a dropdown once the target has more rows than a
 * single page.
 */
export function LinkInput({ linkEntity, value, disabled, onChange }: LinkInputProps) {
  const [records, setRecords] = useState<RecordData[]>([]);
  const [labelFields, setLabelFields] = useState<string[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);

    Promise.all([
      api.get<DataSchema>(`/api/meta/${linkEntity}`),
      api.get<ListResponse>(`/api/v1/data/${linkEntity}?limit=100`),
    ])
      .then(([schema, list]) => {
        if (cancelled) return;
        setLabelFields(
          schema.fields
            .filter((f) => f.fieldType === "Data" || f.fieldType === "Text")
            .slice(0, 2)
            .map((f) => f.fieldname)
        );
        setRecords(list.records);
      })
      .catch((err) => {
        if (!cancelled) setError(err.message ?? `Could not load ${linkEntity}`);
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [linkEntity]);

  if (loading) {
    return <input type="text" value="Loading…" disabled readOnly />;
  }

  if (error) {
    // Falling back to a raw id field keeps the form usable when the target is
    // unreadable to this user, rather than blocking the whole record.
    return (
      <input
        type="text"
        value={value == null ? "" : String(value)}
        disabled={disabled}
        placeholder={`${linkEntity} id`}
        onChange={(e) => onChange(e.target.value)}
      />
    );
  }

  return (
    <select
      value={value == null ? "" : String(value)}
      disabled={disabled}
      onChange={(e) => onChange(e.target.value === "" ? null : e.target.value)}
    >
      <option value="">-- Select {linkEntity} --</option>
      {records.map((record) => (
        <option key={String(record.id)} value={String(record.id)}>
          {describe(record, labelFields)}
        </option>
      ))}
    </select>
  );
}

function describe(record: RecordData, labelFields: string[]): string {
  const label = labelFields
    .map((f) => record[f])
    .filter((v) => v != null && v !== "")
    .join(" ");

  return label || String(record.id);
}
