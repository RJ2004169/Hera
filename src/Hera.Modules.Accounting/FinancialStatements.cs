using System.Data.Common;
using Hera.Core.Expressions;
using Hera.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Modules.Accounting;

/// <summary>
/// One account's balance, with its children folded in.
/// </summary>
public record StatementLine(
    Guid AccountId,
    string Code,
    string Name,
    string Type,
    bool IsGroup,
    /// <summary>This account's own postings, before children are added.</summary>
    decimal OwnBalance,
    /// <summary>Own balance plus every descendant's. What a statement actually shows.</summary>
    decimal Balance,
    List<StatementLine> Children);

/// <summary>
/// The Profit and Loss and Balance Sheet.
///
/// Both are the same underlying calculation — post every ledger line to its account, roll the
/// totals up the tree, present the branches each statement cares about. They differ in which
/// account types they include and in what a balance *means*: a P&amp;L covers movement across a
/// period, a Balance Sheet is a position at a moment.
/// </summary>
public class FinancialStatements
{
    private readonly HeraDbContext _context;

    public FinancialStatements(HeraDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Profit and Loss: revenue less expenses over a period.
    ///
    /// Restricted to Revenue and Expense accounts, because a P&amp;L is about what happened
    /// rather than what is held.
    /// </summary>
    public async Task<(List<StatementLine> Income, List<StatementLine> Expenses, decimal NetProfit)>
        ProfitAndLossAsync(DateTime? from = null, DateTime? to = null)
    {
        var tree = await BuildTreeAsync(from, to);

        var income = Filter(tree, "Revenue");
        var expenses = Filter(tree, "Expense");

        var totalIncome = income.Sum(l => l.Balance);
        var totalExpenses = expenses.Sum(l => l.Balance);

        return (income, expenses, totalIncome - totalExpenses);
    }

    /// <summary>
    /// Balance Sheet: what is held and who has a claim on it, as at a date.
    ///
    /// Assets should equal liabilities plus equity — but only once the profit earned so far is
    /// counted. Profit belongs to the owners and has not yet been moved into a retained
    /// earnings account, so it is added to the equity side; without that the statement never
    /// balances and the discrepancy is exactly the period's profit.
    /// </summary>
    public async Task<(List<StatementLine> Assets, List<StatementLine> Liabilities,
        List<StatementLine> Equity, decimal RetainedProfit, bool Balances)>
        BalanceSheetAsync(DateTime? asAt = null)
    {
        var tree = await BuildTreeAsync(null, asAt);

        var assets = Filter(tree, "Asset");
        var liabilities = Filter(tree, "Liability");
        var equity = Filter(tree, "Equity");

        var revenue = Filter(tree, "Revenue").Sum(l => l.Balance);
        var expenses = Filter(tree, "Expense").Sum(l => l.Balance);
        var retained = revenue - expenses;

        var totalAssets = assets.Sum(l => l.Balance);
        var totalClaims = liabilities.Sum(l => l.Balance) + equity.Sum(l => l.Balance) + retained;

        return (assets, liabilities, equity, retained, totalAssets == totalClaims);
    }

    private static List<StatementLine> Filter(List<StatementLine> roots, string accountType) =>
        roots.Where(r => r.Type == accountType).ToList();

    /// <summary>
    /// Builds the whole chart with balances attached, in two queries: one for the accounts,
    /// one for the postings. Walking the tree with a query per node is how a statement over a
    /// few hundred accounts turns into a few hundred round trips.
    /// </summary>
    private async Task<List<StatementLine>> BuildTreeAsync(DateTime? from, DateTime? to)
    {
        var accounts = await LoadAccountsAsync();
        var balances = await LoadBalancesAsync(from, to);

        return StatementBuilder.Build(accounts, balances);
    }


    private async Task<List<AccountNode>> LoadAccountsAsync()
    {
        var (table, col) = await ResolverAsync(AccountingModule.Account);

        var sql =
            $"SELECT \"id\", \"parent_id\", {col("account_code")}, {col("account_name")}, " +
            $"{col("account_type")}, COALESCE({col("is_group")}, false) FROM \"{table}\"";

        var rows = new List<AccountNode>();
        await using var command = Command(sql);
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            rows.Add(new AccountNode(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetBoolean(5)));
        }

        return rows;
    }

    /// <summary>
    /// Debit minus credit per account, from posted entries only. Drafts and cancelled entries
    /// are not part of the books.
    /// </summary>
    private async Task<Dictionary<Guid, decimal>> LoadBalancesAsync(DateTime? from, DateTime? to)
    {
        var (entryTable, entryCol) = await ResolverAsync(AccountingModule.JournalEntry);
        var (lineTable, lineCol) = await ResolverAsync(AccountingModule.JournalLine);

        var account = Qualify("l", lineCol("account"));
        var debit = $"COALESCE({Qualify("l", lineCol("debit"))}, 0)";
        var credit = $"COALESCE({Qualify("l", lineCol("credit"))}, 0)";
        var entryDate = Qualify("e", entryCol("entry_date"));

        var sql =
            $"SELECT ({account})::uuid AS acct, SUM({debit} - {credit}) " +
            $"FROM \"{lineTable}\" l JOIN \"{entryTable}\" e ON e.\"id\" = l.\"parent_id\" " +
            "WHERE e.\"workflow_state\" = 'Submitted'";

        if (from.HasValue) sql += $" AND ({entryDate})::date >= @from";
        if (to.HasValue) sql += $" AND ({entryDate})::date <= @to";

        sql += $" GROUP BY ({account})::uuid";

        await using var command = Command(sql);
        if (from.HasValue) Param(command, "from", from.Value.Date);
        if (to.HasValue) Param(command, "to", to.Value.Date);

        var balances = new Dictionary<Guid, decimal>();
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            balances[reader.GetGuid(0)] = reader.GetDecimal(1);
        }

        return balances;
    }

    private async Task<(string Table, Func<string, string> Col)> ResolverAsync(string entityName)
    {
        var entity = await _context.EntityDefinitions
            .Include(e => e.Fields)
            .AsNoTracking()
            .FirstAsync(e => e.Name == entityName);

        var lookup = entity.Fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
        return (entity.TableName, field => ExpressionSqlCompiler.ResolveColumn(field, lookup));
    }

    private static string Qualify(string alias, string resolved) =>
        resolved.StartsWith("(\"custom_data\"", StringComparison.Ordinal)
            ? "(" + alias + "." + resolved[1..]
            : $"{alias}.{resolved}";

    private DbCommand Command(string sql)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        var command = connection.CreateCommand();
        command.CommandText = sql;

        var transaction = _context.Database.CurrentTransaction;
        if (transaction != null)
        {
            command.Transaction = transaction.GetDbTransaction();
        }

        return command;
    }

    private static void Param(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
