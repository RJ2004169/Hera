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
  /** Computed per user: "write" or "read". Unreadable fields are omitted entirely. */
  access?: "write" | "read";
  dependsOn?: { kind: string; expr: string };
  validation?: { kind: string; expr: string };
}

export interface DataSchema {
  entity: string;
  label: string;
  version: number;
  isSubmittable: boolean;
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
