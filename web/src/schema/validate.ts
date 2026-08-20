import { evaluate } from "./evaluate";
import type { FieldSchema } from "./types";

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
const PHONE_RE = /^\+?[0-9][0-9\s\-().]{4,}$/;

/**
 * Checks a declared format. This used to guess from whether the field's *name* contained
 * "email", which silently validated `contact_email` and silently did not validate
 * `primary_contact`. The server now declares the format and enforces the same rule.
 */
function checkFormat(field: FieldSchema, value: unknown): string | null {
  const text = String(value);

  switch (field.format) {
    case "Email":
      return EMAIL_RE.test(text) ? null : `${field.label} must be a valid email address`;
    case "Url":
      return /^https?:\/\/\S+$/i.test(text)
        ? null
        : `${field.label} must be a valid web address starting http:// or https://`;
    case "Phone":
      return PHONE_RE.test(text) ? null : `${field.label} must be a valid phone number`;
    default:
      return null;
  }
}

function isBlank(value: unknown): boolean {
  return value === undefined || value === null || value === "";
}

/**
 * True when a field's `dependsOn` rule is satisfied, or when it has none.
 * A hidden field is neither rendered nor validated.
 */
export function isVisible(field: FieldSchema, values: Record<string, unknown>): boolean {
  return evaluate(field.dependsOn?.ast, values);
}

/** Returns an error message for a single field, or null if it is valid. */
export function validateField(
  field: FieldSchema,
  value: unknown,
  values: Record<string, unknown> = {}
): string | null {
  // A field the user cannot see must not block the form.
  if (!isVisible(field, values)) return null;

  if (isBlank(value)) {
    if (field.required && field.fieldType !== "Check") {
      return `${field.label} is required`;
    }
    return null;
  }

  // A declared format applies regardless of field type.
  const formatError = checkFormat(field, value);
  if (formatError) return formatError;

  switch (field.fieldType) {
    case "Data":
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

/**
 * Runs a field's own `validation` rule. Evaluated only when every field it mentions has a
 * value, since a rule spanning two fields cannot be judged until both are filled in.
 */
function checkRule(field: FieldSchema, values: Record<string, unknown>): string | null {
  const ast = field.validation?.ast;
  if (!ast) return null;

  const referenced = referencedFields(ast);
  // An empty array is a real answer, unlike an empty string, so it does not skip the rule.
  if (referenced.some((name) => !Array.isArray(values[name]) && isBlank(values[name]))) {
    return null;
  }

  return evaluate(ast, values)
    ? null
    : `${field.label} does not satisfy: ${field.validation?.expr}`;
}

function referencedFields(node: import("./types").ExpressionNode): string[] {
  if (node.kind === "field") return node.name ? [node.name] : [];
  // For an aggregate it is the collection that must be present, not the child field.
  if (node.kind === "aggregate") return node.collection ? [node.collection] : [];
  if (node.kind === "binary") {
    return [
      ...(node.left ? referencedFields(node.left) : []),
      ...(node.right ? referencedFields(node.right) : []),
    ];
  }
  return [];
}

/** Validates every field, returning a map of fieldname -> error message. */
export function validateAll(
  fields: FieldSchema[],
  values: Record<string, unknown>
): Record<string, string> {
  const errors: Record<string, string> = {};
  for (const field of fields) {
    const message =
      validateField(field, values[field.fieldname], values) ??
      (isVisible(field, values) ? checkRule(field, values) : null);

    if (message) errors[field.fieldname] = message;
  }
  return errors;
}
