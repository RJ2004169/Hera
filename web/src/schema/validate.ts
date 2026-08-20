import type { FieldSchema } from "./types";

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

function looksLikeEmailField(field: FieldSchema): boolean {
  return /email/i.test(field.fieldname) || /email/i.test(field.label);
}

function isBlank(value: unknown): boolean {
  return value === undefined || value === null || value === "";
}

/** Returns an error message for a single field, or null if it is valid. */
export function validateField(field: FieldSchema, value: unknown): string | null {
  if (isBlank(value)) {
    if (field.required && field.fieldType !== "Check") {
      return `${field.label} is required`;
    }
    return null;
  }

  switch (field.fieldType) {
    case "Data":
      if (looksLikeEmailField(field) && !EMAIL_RE.test(String(value))) {
        return `${field.label} must be a valid email address`;
      }
      return null;

    case "Int": {
      const n = Number(value);
      if (!Number.isFinite(n)) return `${field.label} must be a number`;
      if (!Number.isInteger(n)) return `${field.label} must be a whole number`;
      return null;
    }

    case "Float":
    case "Currency": {
      const n = Number(value);
      if (!Number.isFinite(n)) return `${field.label} must be a number`;
      if (field.fieldType === "Currency" && n < 0) {
        return `${field.label} cannot be negative`;
      }
      if (field.precision != null) {
        const decimals = String(value).split(".")[1]?.length ?? 0;
        if (decimals > field.precision) {
          return `${field.label} allows at most ${field.precision} decimal place(s)`;
        }
      }
      return null;
    }

    case "Date":
    case "DateTime":
      if (Number.isNaN(new Date(String(value)).getTime())) {
        return `${field.label} must be a valid date`;
      }
      return null;

    case "Select":
      if (field.options && field.options.length > 0 && !field.options.includes(String(value))) {
        return `${field.label} must be one of: ${field.options.join(", ")}`;
      }
      return null;

    default:
      return null;
  }
}

/** Validates every field, returning a map of fieldname -> error message. */
export function validateAll(
  fields: FieldSchema[],
  values: Record<string, unknown>
): Record<string, string> {
  const errors: Record<string, string> = {};
  for (const field of fields) {
    const message = validateField(field, values[field.fieldname]);
    if (message) errors[field.fieldname] = message;
  }
  return errors;
}
