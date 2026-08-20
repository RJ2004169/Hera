import { useCallback, useEffect, useState } from "react";
import { api } from "../api/client";
import type { TransitionsResponse } from "../schema/types";

interface WorkflowBarProps {
  entity: string;
  recordId: string;
  /** Lets the form disable its inputs once the record is no longer editable. */
  onStateChange: (state: TransitionsResponse) => void;
  /** An amendment is a different record, so the caller navigates rather than refreshing. */
  onAmended: (newRecordId: string) => void;
}

/**
 * Shows a record's lifecycle state and the moves available from it.
 *
 * Which buttons appear comes from the server, which already knows both the legal
 * transitions and whether this user may perform them. Deciding that here would mean
 * duplicating the state machine in the browser and getting it subtly wrong.
 */
export function WorkflowBar({ entity, recordId, onStateChange, onAmended }: WorkflowBarProps) {
  const [info, setInfo] = useState<TransitionsResponse | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    const res = await api.get<TransitionsResponse>(
      `/api/v1/data/${entity}/${recordId}/transitions`
    );
    setInfo(res);
    onStateChange(res);
    return res;
  }, [entity, recordId, onStateChange]);

  useEffect(() => {
    let cancelled = false;
    load().catch((err) => {
      if (!cancelled) setError(err.message ?? "Could not load workflow state");
    });
    return () => {
      cancelled = true;
    };
  }, [load]);

  async function perform(action: string) {
    setBusy(action);
    setError(null);
    try {
      const result = await api.post<{ id: string; amendedFrom?: string }>(
        `/api/v1/data/${entity}/${recordId}/transition/${action}`,
        {}
      );

      if (result.amendedFrom) {
        onAmended(result.id);
        return;
      }

      await load();
    } catch (err) {
      setError(err instanceof Error ? err.message : `Could not ${action}`);
    } finally {
      setBusy(null);
    }
  }

  // Nothing to show for an entity without a lifecycle.
  if (!info || info.state == null) return null;

  return (
    <div className="workflow-bar">
      <span className={`workflow-state state-${info.state.toLowerCase()}`}>{info.state}</span>

      <div className="workflow-actions">
        {info.transitions.map((transition) => (
          <button
            key={transition.action}
            type="button"
            disabled={busy !== null}
            onClick={() => perform(transition.action)}
          >
            {busy === transition.action ? "Working…" : label(transition.action)}
          </button>
        ))}
      </div>

      {error && <span className="workflow-error">{error}</span>}
    </div>
  );
}

function label(action: string): string {
  return action.charAt(0).toUpperCase() + action.slice(1);
}
