import { useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useEntitySchema } from "../schema/useEntitySchema";
import { api } from "../api/client";
import type { ListResponse } from "../schema/types";

interface ListViewProps {
  entity: string;
}

export function ListView({ entity }: ListViewProps) {
  const navigate = useNavigate();
  const { schema, loading: schemaLoading, error: schemaError } = useEntitySchema(entity);
  const [records, setRecords] = useState<Record<string, unknown>[]>([]);
  const [listLoading, setListLoading] = useState(true);
  const [listError, setListError] = useState<string | null>(null);

  useEffect(() => {
    setListLoading(true);
    setListError(null);
    api
      .get<ListResponse>(`/api/v1/data/${entity}`)
      .then((res) => setRecords(res.records))
      .catch((err) => setListError(err.message ?? "Failed to load records"))
      .finally(() => setListLoading(false));
  }, [entity]);

  if (schemaLoading || listLoading) {
    return <div className="loading">Loading…</div>;
  }

  if (schemaError || listError) {
    return <div className="error">Error: {schemaError ?? listError}</div>;
  }

  if (!schema) {
    return <div className="error">No schema found for "{entity}"</div>;
  }

  const listFields = schema.fields.filter((f) => f.fieldname in (records[0] ?? {}));
  const columns = listFields.length > 0 ? listFields : schema.fields.slice(0, 4);

  return (
    <div className="list-view">
      <div className="list-header">
        <h2>{schema.label}</h2>
        <button onClick={() => navigate(`/${entity}/new`)}>+ New {schema.label}</button>
      </div>

      {records.length === 0 ? (
        <p>No records yet.</p>
      ) : (
        <table>
          <thead>
            <tr>
              {columns.map((f) => (
                <th key={f.fieldname}>{f.label}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {records.map((record) => (
              <tr key={String(record.id)} onClick={() => navigate(`/${entity}/${record.id}`)}>
                {columns.map((f) => (
                  <td key={f.fieldname}>{formatValue(record[f.fieldname])}</td>
                ))}
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

function formatValue(value: unknown): string {
  if (value == null) return "";
  return String(value);
}
