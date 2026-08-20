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
 * Labels each candidate using the target entity's declared `displayField`. When an entity
 * does not name one, it falls back to the first text-ish fields — a guess, and marked as
 * such, rather than the default it used to be.
 *
 * Still loads a single page: this wants to become a typeahead against `?filter=` once a
 * target entity has more rows than one page holds.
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
          schema.displayField
            ? [schema.displayField]
            : schema.fields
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
