export type FieldType =
  | "Data"
  | "Text"
  | "Int"
  | "Float"
  | "Currency"
  | "Date"
  | "DateTime"
  | "Select"
  | "Link"
  | "Table"
  | "Check"
  | "Attach"
  | "Json"
  | "Code";

/**
 * A parsed expression, sent by the server so the client never needs its own parser.
 * One of three shapes: a binary node with op/left/right, a field reference, or a literal.
 */
export interface ExpressionNode {
  kind: "binary" | "field" | "literal" | "aggregate";
  op?: string;
  left?: ExpressionNode;
  right?: ExpressionNode;
  name?: string;
  value?: string | number;
  /** Aggregate only: sum, count, min, max, avg. */
  fn?: string;
  /** Aggregate only: the Table field holding the child rows. */
  collection?: string;
  /** Aggregate only: the child field being folded. Absent for count. */
  field?: string;
}

/** A rule attached to a field: its source text, plus the tree to evaluate. */
export interface FieldRule {
  kind: string;
  expr: string;
  ast: ExpressionNode | null;
}

/** A column inside a child-table grid. Never itself a Table field — one level only. */
export interface ChildFieldSchema {
  fieldname: string;
  label: string;
  fieldType: FieldType;
  required: boolean;
  readOnly: boolean;
  precision?: number;
  default?: string;
  linkEntity?: string;
  options?: string[];
}

export interface FieldSchema {
  fieldname: string;
  label: string;
  fieldType: FieldType;
  required: boolean;
  readOnly: boolean;
  default?: string;
  precision?: number;
  /** Target entity for a Link field. */
  linkEntity?: string;
  /** Child entity for a Table field, with its columns carried inline. */
  childEntity?: string;
  childFields?: ChildFieldSchema[];
  options?: string[];
  /** A declared shape for a text value: Email, Url, or Phone. */
  format?: "Email" | "Url" | "Phone";
  /** Computed per user: "write" or "read". Unreadable fields are omitted entirely. */
  access?: "write" | "read";
  dependsOn?: FieldRule;
  validation?: FieldRule;
}

export interface DataSchema {
  entity: string;
  label: string;
  version: number;
  isSubmittable: boolean;
  isTree: boolean;
  /** Which field names a record when referenced elsewhere. Null means fall back to a guess. */
  displayField: string | null;
  fields: FieldSchema[];
}

export interface LayoutField {
  fieldname: string;
  span: number;
  widget: string | null;
}

export interface LayoutSection {
  label: string;
  columns: number;
  collapsed: boolean;
  fields: LayoutField[];
}

export interface FormLayoutSchema {
  entity: string;
  viewType: string;
  version: number;
  sections: LayoutSection[];
}

export interface RecordData {
  id: string;
  [key: string]: unknown;
}

export interface ListResponse {
  entity: string;
  count: number;
  hasMore: boolean;
  nextCursor: string | null;
  records: RecordData[];
}

/** A move available from a record's current state. */
export interface AvailableTransition {
  action: string;
  to: string | null;
  createsAmendment: boolean;
}

/**
 * A record's lifecycle position. `state` is null for an entity with no workflow, in which
 * case `editable` is always true.
 */
export interface TransitionsResponse {
  state: string | null;
  editable: boolean;
  transitions: AvailableTransition[];
}
