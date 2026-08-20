import { FieldInput } from "./FieldInput";
import type { ChildFieldSchema, FieldSchema } from "../schema/types";

type ChildRow = Record<string, unknown>;

interface ChildTableGridProps {
  field: FieldSchema;
  rows: ChildRow[];
  disabled?: boolean;
  onChange: (rows: ChildRow[]) => void;
}

/**
 * Editable grid for a child-table field — invoice line items and anything shaped like them.
 *
 * The whole array is sent on save and replaces what the server holds, so this component
 * owns the full set rather than tracking per-row edits. The columns come from the schema's
 * inline `childFields`, so no entity-specific code is involved.
 */
export function ChildTableGrid({ field, rows, disabled, onChange }: ChildTableGridProps) {
  const columns = field.childFields ?? [];

  if (columns.length === 0) {
    return <p className="grid-empty">No columns defined for {field.label}.</p>;
  }

  function updateCell(rowIndex: number, fieldname: string, value: unknown) {
    onChange(rows.map((row, i) => (i === rowIndex ? { ...row, [fieldname]: value } : row)));
  }

  function addRow() {
    const blank: ChildRow = {};
    for (const column of columns) {
      blank[column.fieldname] = column.default ?? "";
    }
    onChange([...rows, blank]);
  }

  function removeRow(rowIndex: number) {
    onChange(rows.filter((_, i) => i !== rowIndex));
  }

  return (
    <div className="child-grid">
      <div className="child-grid-scroll">
        <table>
          <thead>
            <tr>
              {columns.map((column) => (
                <th key={column.fieldname}>
                  {column.label}
                  {column.required && <span className="required">*</span>}
                </th>
              ))}
              {!disabled && <th className="child-grid-actions" />}
            </tr>
          </thead>
          <tbody>
            {rows.length === 0 ? (
              <tr>
                <td colSpan={columns.length + (disabled ? 0 : 1)} className="grid-empty">
                  No rows yet.
                </td>
              </tr>
            ) : (
              rows.map((row, rowIndex) => (
                // Child rows have no stable client-side identity until saved, and reordering
                // is not supported, so the index is a sound key here.
                <tr key={rowIndex}>
                  {columns.map((column) => (
                    <td key={column.fieldname}>
                      <FieldInput
                        field={asFieldSchema(column)}
                        value={row[column.fieldname]}
                        onChange={(v) => updateCell(rowIndex, column.fieldname, v)}
                      />
                    </td>
                  ))}
                  {!disabled && (
                    <td className="child-grid-actions">
                      <button
                        type="button"
                        aria-label={`Remove row ${rowIndex + 1}`}
                        onClick={() => removeRow(rowIndex)}
                      >
                        ×
                      </button>
                    </td>
                  )}
                </tr>
              ))
            )}
          </tbody>
        </table>
      </div>

      {!disabled && (
        <button type="button" className="child-grid-add" onClick={addRow}>
          + Add row
        </button>
      )}
    </div>
  );
}

/** Child columns carry a subset of the parent field shape; FieldInput wants the full one. */
function asFieldSchema(column: ChildFieldSchema): FieldSchema {
  return { ...column, access: "write" };
}
