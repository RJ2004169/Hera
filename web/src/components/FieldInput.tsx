import { LinkInput } from "./LinkInput";
import type { FieldSchema } from "../schema/types";

interface FieldInputProps {
  field: FieldSchema;
  value: unknown;
  onChange: (value: unknown) => void;
}

export function FieldInput({ field, value, onChange }: FieldInputProps) {
  const disabled = field.readOnly;
  const stringValue = value == null ? "" : String(value);

  switch (field.fieldType) {
    case "Check":
      return (
        <input
          type="checkbox"
          checked={Boolean(value)}
          disabled={disabled}
          onChange={(e) => onChange(e.target.checked)}
        />
      );

    case "Int":
    case "Float":
    case "Currency":
      return (
        <input
          type="number"
          step={field.fieldType === "Int" ? 1 : "any"}
          value={stringValue}
          disabled={disabled}
          onChange={(e) => onChange(e.target.value === "" ? null : Number(e.target.value))}
        />
      );

    case "Date":
      return (
        <input
          type="date"
          value={stringValue}
          disabled={disabled}
          onChange={(e) => onChange(e.target.value)}
        />
      );

    case "DateTime":
      return (
        <input
          type="datetime-local"
          value={stringValue}
          disabled={disabled}
          onChange={(e) => onChange(e.target.value)}
        />
      );

    case "Select":
      return (
        <select value={stringValue} disabled={disabled} onChange={(e) => onChange(e.target.value)}>
          <option value="">-- Select --</option>
          {(field.options ?? []).map((opt) => (
            <option key={opt} value={opt}>
              {opt}
            </option>
          ))}
        </select>
      );

    case "Text":
    case "Code":
      return (
        <textarea
          value={stringValue}
          disabled={disabled}
          rows={4}
          onChange={(e) => onChange(e.target.value)}
        />
      );

    case "Link":
      // Without a target there is nothing to pick from, so fall back to a raw id.
      return field.linkEntity ? (
        <LinkInput
          linkEntity={field.linkEntity}
          value={value}
          disabled={disabled}
          onChange={onChange}
        />
      ) : (
        <input
          type="text"
          placeholder="record id"
          value={stringValue}
          disabled={disabled}
          onChange={(e) => onChange(e.target.value)}
        />
      );

    case "Table":
      // Rendered by FormRenderer as a full-width grid, not as an inline control.
      return null;

    case "Data":
    default:
      return (
        <input
          type="text"
          value={stringValue}
          disabled={disabled}
          onChange={(e) => onChange(e.target.value)}
        />
      );
  }
}
