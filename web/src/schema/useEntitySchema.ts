import { useEffect, useState } from "react";
import { api } from "../api/client";
import type { DataSchema, FormLayoutSchema } from "./types";

export function useEntitySchema(entity: string) {
  const [schema, setSchema] = useState<DataSchema | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);
    api
      .get<DataSchema>(`/api/meta/${entity}`)
      .then((data) => {
        if (!cancelled) setSchema(data);
      })
      .catch((err) => {
        if (!cancelled) setError(err.message ?? "Failed to load schema");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [entity]);

  return { schema, loading, error };
}

export function useFormLayout(entity: string, viewType: string = "Form") {
  const [layout, setLayout] = useState<FormLayoutSchema | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);
    api
      .get<FormLayoutSchema>(`/api/meta/${entity}/layout/${viewType}`)
      .then((data) => {
        if (!cancelled) setLayout(data);
      })
      .catch((err) => {
        if (!cancelled) setError(err.message ?? "Failed to load layout");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, [entity, viewType]);

  return { layout, loading, error };
}
