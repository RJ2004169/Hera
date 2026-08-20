import { useCallback, useEffect, useState } from "react";
import { useNavigate } from "react-router-dom";
import { useEntitySchema } from "../schema/useEntitySchema";
import { api } from "../api/client";
import type { ListResponse, RecordData } from "../schema/types";

interface ListViewProps {
  entity: string;
}

const PAGE_SIZE = 25;

export function ListView({ entity }: ListViewProps) {
  const navigate = useNavigate();
  const { schema, loading: schemaLoading, error: schemaError } = useEntitySchema(entity);

  const [records, setRecords] = useState<RecordData[]>([]);
  const [cursor, setCursor] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(false);
  const [listLoading, setListLoading] = useState(true);
  const [loadingMore, setLoadingMore] = useState(false);
  const [listError, setListError] = useState<string | null>(null);

  const fetchPage = useCallback(
    async (from: string | null) => {
      const params = new URLSearchParams({ limit: String(PAGE_SIZE) });
      if (from) params.set("cursor", from);
      return api.get<ListResponse>(`/api/v1/data/${entity}?${params}`);
    },
    [entity]
  );

  useEffect(() => {
    let cancelled = false;
    setListLoading(true);
    setListError(null);
    setRecords([]);
    setCursor(null);

    fetchPage(null)
      .then((res) => {
        if (cancelled) return;
        setRecords(res.records);
        setHasMore(res.hasMore);
        setCursor(res.nextCursor);
      })
      .catch((err) => {
        if (!cancelled) setListError(err.message ?? "Failed to load records");
      })
      .finally(() => {
        if (!cancelled) setListLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [fetchPage]);

  async function loadMore() {
    if (!cursor || loadingMore) return;
    setLoadingMore(true);
    try {
      const res = await fetchPage(cursor);
      // Append rather than replace: this is keyset pagination, so each page
      // seeks past the last row rather than re-reading from the start.
      setRecords((prev) => [...prev, ...res.records]);
      setHasMore(res.hasMore);
      setCursor(res.nextCursor);
    } catch (err) {
      setListError(err instanceof Error ? err.message : "Failed to load more records");
    } finally {
      setLoadingMore(false);
    }
  }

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
        <>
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

          <div className="list-footer">
            <span className="row-count">
              {records.length} {records.length === 1 ? "record" : "records"}
              {hasMore ? " so far" : ""}
            </span>
            {hasMore && (
              <button onClick={loadMore} disabled={loadingMore}>
                {loadingMore ? "Loading…" : "Load more"}
              </button>
            )}
          </div>
        </>
      )}
    </div>
  );
}

function formatValue(value: unknown): string {
  if (value == null) return "";
  return String(value);
}
