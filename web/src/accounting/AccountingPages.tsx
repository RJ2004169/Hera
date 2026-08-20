import { Fragment, useEffect, useState } from "react";
import type { ReactNode } from "react";
import { NavLink, Route, Routes } from "react-router-dom";
import { api } from "../api/client";
import type {
  BalanceSheet,
  ChartNode,
  LedgerIntegrity,
  ProfitAndLoss,
  StatementLine,
  TrialBalance,
} from "./types";

/** Money is shown to two places, and never as a bare float. */
function money(value: number): string {
  return value.toLocaleString(undefined, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  });
}

/**
 * Loads once on mount and reports failure rather than rendering an empty report — a blank
 * balance sheet and a failed request look identical otherwise, and only one of them is fine.
 */
function useReport<T>(path: string) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    setError(null);

    api
      .get<T>(path)
      .then((res) => {
        if (!cancelled) setData(res);
      })
      .catch((err) => {
        if (!cancelled) setError(err.message ?? "Could not load this report");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [path]);

  return { data, error, loading };
}

export function AccountingArea() {
  return (
    <div className="accounting">
      <nav className="sub-nav">
        <NavLink to="/accounting/chart">Chart of Accounts</NavLink>
        <NavLink to="/accounting/trial-balance">Trial Balance</NavLink>
        <NavLink to="/accounting/profit-and-loss">Profit &amp; Loss</NavLink>
        <NavLink to="/accounting/balance-sheet">Balance Sheet</NavLink>
      </nav>

      <Routes>
        <Route path="chart" element={<ChartPage />} />
        <Route path="trial-balance" element={<TrialBalancePage />} />
        <Route path="profit-and-loss" element={<ProfitAndLossPage />} />
        <Route path="balance-sheet" element={<BalanceSheetPage />} />
        <Route path="*" element={<ChartPage />} />
      </Routes>
    </div>
  );
}

function ChartPage() {
  const { data, error, loading } = useReport<{ chart: ChartNode[] }>("/api/accounting/chart");

  if (loading) return <div className="loading">Loading…</div>;
  if (error) return <div className="error">{error}</div>;

  return (
    <div className="report">
      <h2>Chart of Accounts</h2>
      <table className="admin-table">
        <thead>
          <tr>
            <th>Code</th>
            <th>Account</th>
            <th>Type</th>
          </tr>
        </thead>
        <tbody>{data?.chart.map((n) => renderChartRow(n, 0))}</tbody>
      </table>
    </div>
  );
}

function renderChartRow(node: ChartNode, depth: number): ReactNode {
  return (
    <Fragment key={node.id}>
      <tr className={node.isGroup ? "group-row" : undefined}>
        <td><code>{node.code}</code></td>
        <td style={{ paddingLeft: `${0.9 + depth * 1.4}rem` }}>
          {node.name}
          {/* Groups organise the chart; only the leaves can be posted to. */}
          {node.isGroup && <span className="tag">group</span>}
        </td>
        <td>{node.type}</td>
      </tr>
      {node.children.map((child) => renderChartRow(child, depth + 1))}
    </Fragment>
  );
}

function TrialBalancePage() {
  const { data, error, loading } = useReport<TrialBalance>("/api/accounting/trial-balance");
  const integrity = useReport<LedgerIntegrity>("/api/accounting/integrity");

  if (loading) return <div className="loading">Loading…</div>;
  if (error) return <div className="error">{error}</div>;

  return (
    <div className="report">
      <h2>Trial Balance</h2>

      {/* Not decoration: a non-zero imbalance means something wrote to the ledger without
          going through the posting rules, which is an incident rather than a rounding issue. */}
      {integrity.data && !integrity.data.healthy && (
        <div className="error">{integrity.data.message}</div>
      )}

      <table className="admin-table numeric">
        <thead>
          <tr>
            <th>Code</th>
            <th>Account</th>
            <th className="right">Debit</th>
            <th className="right">Credit</th>
          </tr>
        </thead>
        <tbody>
          {data?.rows.map((r) => (
            <tr key={r.code}>
              <td><code>{r.code}</code></td>
              <td>{r.account}</td>
              <td className="right">{r.debit ? money(r.debit) : ""}</td>
              <td className="right">{r.credit ? money(r.credit) : ""}</td>
            </tr>
          ))}
        </tbody>
        <tfoot>
          <tr>
            <td colSpan={2}>Total</td>
            <td className="right">{money(data?.totalDebit ?? 0)}</td>
            <td className="right">{money(data?.totalCredit ?? 0)}</td>
          </tr>
        </tfoot>
      </table>

      {data && !data.balanced && (
        <div className="error">Debits and credits do not agree.</div>
      )}

      {data?.rows.length === 0 && <p className="admin-empty">Nothing posted yet.</p>}
    </div>
  );
}

function StatementSection({ title, lines }: { title: string; lines: StatementLine[] }) {
  return (
    <>
      <tr className="section-row">
        <td colSpan={3}>{title}</td>
      </tr>
      {lines.map((l) => renderStatementRow(l, 0))}
      {lines.length === 0 && (
        <tr>
          <td colSpan={3} className="admin-empty">Nothing here yet.</td>
        </tr>
      )}
    </>
  );
}

function renderStatementRow(line: StatementLine, depth: number): ReactNode {
  return (
    <Fragment key={line.code}>
      <tr className={line.isGroup ? "group-row" : undefined}>
        <td><code>{line.code}</code></td>
        <td style={{ paddingLeft: `${0.9 + depth * 1.4}rem` }}>{line.account}</td>
        <td className="right">{money(line.balance)}</td>
      </tr>
      {line.children.map((child) => renderStatementRow(child, depth + 1))}
    </Fragment>
  );
}

function ProfitAndLossPage() {
  const { data, error, loading } = useReport<ProfitAndLoss>("/api/accounting/profit-and-loss");

  if (loading) return <div className="loading">Loading…</div>;
  if (error) return <div className="error">{error}</div>;
  if (!data) return null;

  return (
    <div className="report">
      <h2>Profit &amp; Loss</h2>
      <table className="admin-table numeric">
        <tbody>
          <StatementSection title="Income" lines={data.income} />
          <StatementSection title="Expenses" lines={data.expenses} />
        </tbody>
        <tfoot>
          <tr>
            <td colSpan={2}>Net profit</td>
            <td className="right">{money(data.netProfit)}</td>
          </tr>
        </tfoot>
      </table>
    </div>
  );
}

function BalanceSheetPage() {
  const { data, error, loading } = useReport<BalanceSheet>("/api/accounting/balance-sheet");

  if (loading) return <div className="loading">Loading…</div>;
  if (error) return <div className="error">{error}</div>;
  if (!data) return null;

  return (
    <div className="report">
      <h2>Balance Sheet</h2>
      <table className="admin-table numeric">
        <tbody>
          <StatementSection title="Assets" lines={data.assets} />
          <StatementSection title="Liabilities" lines={data.liabilities} />
          <StatementSection title="Equity" lines={data.equity} />
          {/* Profit earned but not yet moved to retained earnings still belongs to the
              owners, so it sits on the equity side. Without it nothing balances. */}
          <tr>
            <td />
            <td style={{ paddingLeft: "2.3rem" }}>Retained profit</td>
            <td className="right">{money(data.retainedProfit)}</td>
          </tr>
        </tbody>
        <tfoot>
          <tr>
            <td colSpan={2}>Total assets</td>
            <td className="right">{money(data.totalAssets)}</td>
          </tr>
          <tr>
            <td colSpan={2}>Total liabilities &amp; equity</td>
            <td className="right">{money(data.totalLiabilities + data.totalEquity)}</td>
          </tr>
        </tfoot>
      </table>

      {!data.balances && (
        <div className="error">
          Assets do not equal liabilities plus equity. The books are inconsistent.
        </div>
      )}
    </div>
  );
}
