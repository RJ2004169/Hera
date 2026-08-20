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

export interface FieldSchema {
  fieldname: string;
  label: string;
  fieldType: FieldType;
  required: boolean;
  readOnly: boolean;
  default?: string;
  precision?: number;
  linkEntity?: string;
  options?: string[];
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
