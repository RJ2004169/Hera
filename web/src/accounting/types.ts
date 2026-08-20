/** A node in the Chart of Accounts. */
export interface ChartNode {
  id: string;
  code: string;
  name: string;
  type: string;
  isGroup: boolean;
  children: ChartNode[];
}

export interface TrialBalanceRow {
  code: string;
  account: string;
  type: string;
  debit: number;
  credit: number;
}

export interface TrialBalance {
  rows: TrialBalanceRow[];
  totalDebit: number;
  totalCredit: number;
  balanced: boolean;
}

/** A line on a financial statement, with its children folded in. */
export interface StatementLine {
  code: string;
  account: string;
  isGroup: boolean;
  balance: number;
  children: StatementLine[];
}

export interface ProfitAndLoss {
  income: StatementLine[];
  expenses: StatementLine[];
  totalIncome: number;
  totalExpenses: number;
  netProfit: number;
}

export interface BalanceSheet {
  assets: StatementLine[];
  liabilities: StatementLine[];
  equity: StatementLine[];
  totalAssets: number;
  totalLiabilities: number;
  totalEquity: number;
  retainedProfit: number;
  balances: boolean;
}

export interface LedgerIntegrity {
  imbalance: number;
  healthy: boolean;
  message: string;
}
