import type { ExpressionNode } from "./types";

/**
 * Evaluates an expression tree sent by the server.
 *
 * Note what this file is *not*: a parser. The server ships the parsed tree in the schema,
 * so the grammar has exactly one implementation and this side cannot drift from it. What
 * remains is a walk over three node kinds.
 *
 * The comparison rules mirror the C# evaluator and SQL: a missing value fails every
 * comparison except `!=`, and anything that looks numeric is compared as a number so that
 * 9 does not sort after 10.
 */
export function evaluate(
  node: ExpressionNode | null | undefined,
  record: Record<string, unknown>
): boolean {
  if (!node) return true;

  if (node.kind === "binary") {
    if (node.op === "and") {
      return evaluate(node.left, record) && evaluate(node.right, record);
    }
    if (node.op === "or") {
      return evaluate(node.left, record) || evaluate(node.right, record);
    }
    return compare(node.op, resolve(node.left, record), resolve(node.right, record));
  }

  return truthy(resolve(node, record));
}

/**
 * Folds a child collection to a single value, matching the server's rules exactly:
 * an absent collection is null (so the rule is skipped), an empty one sums to zero
 * (so an emptied grid fails a total-matches-lines rule rather than passing).
 */
function aggregate(node: ExpressionNode, record: Record<string, unknown>): number | null {
  const rows = record[node.collection ?? ""];
  if (!Array.isArray(rows)) return null;

  if (node.fn === "count") return rows.length;

  const numbers = rows
    .map((row) => asNumber((row as Record<string, unknown>)[node.field ?? ""]))
    .filter((n): n is number => n !== null);

  switch (node.fn) {
    case "sum":
      return numbers.reduce((total, n) => total + n, 0);
    case "min":
      return numbers.length === 0 ? null : Math.min(...numbers);
    case "max":
      return numbers.length === 0 ? null : Math.max(...numbers);
    case "avg":
      return numbers.length === 0
        ? null
        : numbers.reduce((total, n) => total + n, 0) / numbers.length;
    default:
      return null;
  }
}

function resolve(
  node: ExpressionNode | null | undefined,
  record: Record<string, unknown>
): unknown {
  if (!node) return null;
  if (node.kind === "literal") return node.value ?? null;
  if (node.kind === "aggregate") return aggregate(node, record);
  if (node.kind === "field") {
    const value = record[node.name ?? ""];
    return value === undefined || value === "" ? null : value;
  }
  return evaluate(node, record);
}

function compare(op: string | undefined, left: unknown, right: unknown): boolean {
  if (left === null || right === null) {
    // Only equality means anything against an absent value.
    if (op === "==") return left === null && right === null;
    if (op === "!=") return !(left === null && right === null);
    return false;
  }

  const order = order2(left, right);

  switch (op) {
    case "==":
      return order === 0;
    case "!=":
      return order !== 0;
    case ">":
      return order > 0;
    case "<":
      return order < 0;
    case ">=":
      return order >= 0;
    case "<=":
      return order <= 0;
    default:
      return false;
  }
}

function order2(left: unknown, right: unknown): number {
  const leftNumber = asNumber(left);
  const rightNumber = asNumber(right);
  if (leftNumber !== null && rightNumber !== null) {
    return leftNumber === rightNumber ? 0 : leftNumber < rightNumber ? -1 : 1;
  }

  const leftText = String(left);
  const rightText = String(right);
  return leftText === rightText ? 0 : leftText < rightText ? -1 : 1;
}

function asNumber(value: unknown): number | null {
  if (typeof value === "number") return Number.isFinite(value) ? value : null;
  if (typeof value === "boolean") return value ? 1 : 0;
  if (typeof value === "string" && value.trim() !== "") {
    const parsed = Number(value);
    return Number.isFinite(parsed) ? parsed : null;
  }
  return null;
}

function truthy(value: unknown): boolean {
  if (value === null || value === undefined) return false;
  if (typeof value === "boolean") return value;
  if (typeof value === "string") return value.length > 0;
  if (typeof value === "number") return value !== 0;
  return true;
}
