using Hera.Infrastructure;
using System.Data.Common;
using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Modules.Accounting;

/// <summary>One account's side of the trial balance.</summary>
public record TrialBalanceRow(
    string AccountCode,
    string AccountName,
    string AccountType,
    decimal Debit,
    decimal Credit);

/// <summary>
/// The accounting rules the expression grammar cannot reach.
///
/// Most of the ledger is ordinary metadata — the balance rule, immutability after posting,
/// required fields — and deliberately so. Two rules are not, and both fail for the same
/// reason: they depend on a property of a *linked* record, and the grammar cannot traverse a
/// Link. <c>account.is_group == false</c> is not expressible today. The limitation is
/// recorded rather than hidden; if link traversal is added later, these move back to metadata.
///
/// **Column references are resolved, never hardcoded.** Where a field lives is a metadata
/// decision: fields defined through the admin API are JSONB-backed, so <c>period</c> is
/// <c>custom_data-&gt;&gt;'period'</c> and not a column at all. Module SQL that assumes
/// otherwise breaks the moment an entity is defined the ordinary way — which is exactly what
/// happened when this was first written.
/// </summary>
public class GlPostingService
{
    private readonly HeraDbContext _context;

    public GlPostingService(HeraDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Resolves a field to its SQL expression for a given entity, honouring storage mode and
    /// adding whatever cast the type needs. Shared with filters and permission rules, so the
    /// module cannot drift from how the platform reads the same data.
    /// </summary>
    private async Task<(string Table, Func<string, string> Col)> ResolverAsync(string entityName)
    {
        var entity = await _context.EntityDefinitions
            .Include(e => e.Fields)
            .AsNoTracking()
            .FirstAsync(e => e.Name == entityName);

        var lookup = entity.Fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);

        return (entity.TableName, field => ExpressionSqlCompiler.ResolveColumn(field, lookup));
    }

    /// <summary>
    /// Checks the rules that must hold before an entry is posted. Returns the problems found;
    /// empty means the entry may post.
    /// </summary>
    public async Task<List<string>> CheckPostableAsync(Guid entryId)
    {
        var problems = new List<string>();

        var state = await GetPeriodStateAsync(entryId);
        if (state == null)
        {
            problems.Add("This entry has no fiscal period.");
        }
        else
        {
            problems.AddRange(PeriodPolicy.Refusals(state.Status, state.IsAdjustment));
        }

        problems.AddRange(await FindGroupAccountPostingsAsync(entryId));
        problems.AddRange(await FindMalformedLinesAsync(entryId));

        return problems;
    }

    private record PeriodState(string Status, bool IsAdjustment);

    private async Task<PeriodState?> GetPeriodStateAsync(Guid entryId)
    {
        var (entryTable, entryCol) = await ResolverAsync("gl_entry");
        var (periodTable, periodCol) = await ResolverAsync("fiscal_period");

        // The Link is stored as text when JSONB-backed, so it is cast for the join.
        var sql = $"""
            SELECT {Qualify("p", periodCol("status"))},
                   COALESCE({Qualify("e", entryCol("is_adjustment"))}, false)
            FROM "{entryTable}" e
            JOIN "{periodTable}" p ON p."id" = ({Qualify("e", entryCol("period"))})::uuid
            WHERE e."id" = @id
            """;

        await using var command = Command(sql);
        Param(command, "id", entryId);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync() || reader.IsDBNull(0)) return null;

        return new PeriodState(reader.GetString(0), !reader.IsDBNull(1) && reader.GetBoolean(1));
    }

    /// <summary>
    /// Group accounts organise the chart; they do not hold money. Posting to one makes every
    /// subtotal wrong in a way that is hard to spot afterwards, because the amount sits at the
    /// group and never appears in any leaf.
    /// </summary>
    private async Task<List<string>> FindGroupAccountPostingsAsync(Guid entryId)
    {
        var (lineTable, lineCol) = await ResolverAsync("gl_entry_line");
        var (acctTable, acctCol) = await ResolverAsync("gl_account");

        var sql = $"""
            SELECT {Qualify("a", acctCol("account_name"))}
            FROM "{lineTable}" l
            JOIN "{acctTable}" a ON a."id" = ({Qualify("l", lineCol("account"))})::uuid
            WHERE l."parent_id" = @id AND {Qualify("a", acctCol("is_group"))} = true
            """;

        var names = new List<string>();
        await using var command = Command(sql);
        Param(command, "id", entryId);

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names
            .Select(n => $"'{n}' is a group account and cannot be posted to directly.")
            .ToList();
    }

    /// <summary>
    /// A line carries a debit or a credit — never both, never neither, never negative. A
    /// negative amount is always a mistake: the correct expression is to swap the sides.
    /// </summary>
    private async Task<List<string>> FindMalformedLinesAsync(Guid entryId)
    {
        var (lineTable, lineCol) = await ResolverAsync("gl_entry_line");
        var (acctTable, acctCol) = await ResolverAsync("gl_account");

        var debit = $"COALESCE({Qualify("l", lineCol("debit"))}, 0)";
        var credit = $"COALESCE({Qualify("l", lineCol("credit"))}, 0)";

        var sql = $"""
            SELECT {Qualify("a", acctCol("account_name"))} AS label, {debit} AS d, {credit} AS c
            FROM "{lineTable}" l
            JOIN "{acctTable}" a ON a."id" = ({Qualify("l", lineCol("account"))})::uuid
            WHERE l."parent_id" = @id
              AND (
                    ({debit} <> 0 AND {credit} <> 0)
                 OR ({debit} =  0 AND {credit} =  0)
                 OR {debit} < 0 OR {credit} < 0
              )
            """;

        var problems = new List<string>();
        await using var command = Command(sql);
        Param(command, "id", entryId);

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var label = reader.GetString(0);
            var d = reader.GetDecimal(1);
            var c = reader.GetDecimal(2);

            problems.Add(d < 0 || c < 0
                ? $"'{label}' has a negative amount. Swap the debit and credit instead."
                : $"'{label}' must carry either a debit or a credit, not both and not neither.");
        }

        return problems;
    }

    /// <summary>
    /// The trial balance: every posted line, grouped by account.
    ///
    /// Only Submitted entries count. A draft is work in progress and a cancelled entry is a
    /// record that something was withdrawn; neither belongs in the books.
    /// </summary>
    public async Task<List<TrialBalanceRow>> GetTrialBalanceAsync(Guid? periodId = null)
    {
        var (entryTable, entryCol) = await ResolverAsync("gl_entry");
        var (lineTable, lineCol) = await ResolverAsync("gl_entry_line");
        var (acctTable, acctCol) = await ResolverAsync("gl_account");

        var code = Qualify("a", acctCol("account_code"));
        var name = Qualify("a", acctCol("account_name"));
        var type = Qualify("a", acctCol("account_type"));

        var sql = $"""
            SELECT {code}, {name}, {type},
                   SUM(COALESCE({Qualify("l", lineCol("debit"))}, 0))  AS debit,
                   SUM(COALESCE({Qualify("l", lineCol("credit"))}, 0)) AS credit
            FROM "{lineTable}" l
            JOIN "{entryTable}" e ON e."id" = l."parent_id"
            JOIN "{acctTable}"  a ON a."id" = ({Qualify("l", lineCol("account"))})::uuid
            WHERE e."workflow_state" = 'Submitted'
            """;

        if (periodId.HasValue)
        {
            sql += $" AND ({Qualify("e", entryCol("period"))})::uuid = @period";
        }

        sql += $" GROUP BY {code}, {name}, {type} ORDER BY {code}";

        await using var command = Command(sql);
        if (periodId.HasValue)
        {
            Param(command, "period", periodId.Value);
        }

        var rows = new List<TrialBalanceRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new TrialBalanceRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetDecimal(3),
                reader.GetDecimal(4)));
        }

        return rows;
    }

    /// <summary>
    /// Sums every posted line in the system. Correct books total exactly zero.
    ///
    /// This is the check that does not care *how* the books were broken — a bug, a bulk
    /// import, someone in psql at 2am. Application validation only protects the paths that run
    /// through it; this notices when something did not.
    /// </summary>
    public async Task<decimal> GetLedgerImbalanceAsync()
    {
        var (entryTable, _) = await ResolverAsync("gl_entry");
        var (lineTable, lineCol) = await ResolverAsync("gl_entry_line");

        var sql = $"""
            SELECT COALESCE(SUM(
                COALESCE({Qualify("l", lineCol("debit"))}, 0)
              - COALESCE({Qualify("l", lineCol("credit"))}, 0)), 0)
            FROM "{lineTable}" l
            JOIN "{entryTable}" e ON e."id" = l."parent_id"
            WHERE e."workflow_state" = 'Submitted'
            """;

        await using var command = Command(sql);
        var result = await command.ExecuteScalarAsync();

        return result is null or DBNull ? 0m : Convert.ToDecimal(result);
    }

    /// <summary>
    /// Prefixes a resolved column with its table alias. A JSONB reference already carries its
    /// own parentheses, so the alias goes inside them rather than in front.
    /// </summary>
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
