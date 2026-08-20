import type { FieldType } from "../schema/types";

/** What the signed-in user is allowed to do, used to decide whether to offer the admin area. */
export interface Capabilities {
  userId: string;
  email: string;
  roles: string[];
  canAdminister: boolean;
}

export interface AdminEntitySummary {
  name: string;
  label: string;
  tableName: string;
  isCustom: boolean;
  isChildTable: boolean;
  isSubmittable: boolean;
  version: number;
  module: string | null;
  fieldCount: number;
}

/**
 * A field as the *editor* sees it — the raw definition, not the render schema. Includes the
 * storage and ordering properties a form has no use for but an author needs.
 */
export interface AdminField {
  fieldName: string;
  label: string;
  fieldType: FieldType;
  storageMode: "Column" | "JsonbKey";
  isRequired: boolean;
  isUnique: boolean;
  isReadOnly: boolean;
  inListView: boolean;
  options: string | null;
  precision: number | null;
  defaultValue: string | null;
  validationExpression: string | null;
  dependsOn: string | null;
  sortOrder: number;
  /** False for Column-backed fields: dropping one needs a reviewed migration. */
  canRemove: boolean;
}

export interface AdminEntityDetail {
  name: string;
  label: string;
  tableName: string;
  isCustom: boolean;
  isChildTable: boolean;
  isSubmittable: boolean;
  version: number;
  fields: AdminField[];
}

export interface FieldTypeInfo {
  name: FieldType;
  /** Link and Table need the name of the entity they point at. */
  requiresTarget: boolean;
  /** Select needs its list of choices. */
  requiresChoices: boolean;
}

export interface AdminModule {
  id: string;
  name: string;
  label: string;
}

export interface AdminRole {
  id: string;
  name: string;
  isSystem: boolean;
}

export interface Grant {
  id: string;
  role: string;
  entity: string | null;
  field: string | null;
  permission: string;
  condition: string | null;
}

/** Mirrors PermissionType server-side. */
export const PERMISSIONS = [
  "Read",
  "Write",
  "Create",
  "Delete",
  "Submit",
  "Cancel",
  "Amend",
  "Administer",
] as const;
