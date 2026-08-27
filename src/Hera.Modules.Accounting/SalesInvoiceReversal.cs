using System.Data.Common;
using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Modules.Accounting;

/// <summary>
/// Reverses the ledger entry raised by a sales invoice when that invoice is cancelled.
///
/// Cancelling a document that has already hit the books cannot simply delete its entry. A
/// posted entry is a historical assertion — that on a given date the business recorded a sale —
/// and deleting it rewrites history, breaks any statement already produced from it, and leaves
/// an audit trail with a hole in it. The accounting answer is to leave the original alone and
/// post an equal and opposite entry, so the two net to nothing and both remain visible.
///
/// Without this, cancelling an invoice left its revenue and receivable on the books
/// permanently: the document said cancelled and the ledger said sold.
/// </summary>
public class SalesInvoiceReversal : ITransitionEffect
{
    private readonly HeraDbContext _context;

    public SalesInvoiceReversal(HeraDbContext context)
    {
        _context = context;
    }

    public bool AppliesTo(EntityDefinition entity, string action) =>
        entity.Name == AccountingModule.SalesInvoice
        && string.Equals(action, "cancel", StringComparison.OrdinalIgnoreCase);

    public async Task ApplyAsync(EntityDefinition entity, Guid recordId)
    {
        var original = await FindPostedEntryAsync(recordId);

        // An invoice cancelled before it was ever submitted never reached the ledger, so there
        // is nothing to undo. That is a normal path, not a failure.
        if (original == null) return;

        if (await AlreadyReversedAsync(original.Value))
        {
            return;
        }

        var period = await FindReversalPeriodAsync();
        if (period == null)
        {
            throw new InvalidOperationException(
                "No open fiscal period is available to post the reversal into. Reopen a period "
                + "before cancelling this invoice, so the reversal lands somewhere valid.");
        }

        await WriteReversalAsync(original.Value, period.Value);
    }

    /// <summary>
    /// The submitted entry this invoice raised, found by provenance rather than by narration.
    /// </summary>
    private async Task<Guid?> FindPostedEntryAsync(Guid invoiceId)
    {
        var (table, col) = await ResolverAsync(AccountingModule.JournalEntry);

        await using var command = Command(
            $"SELECT \"id\" FROM \"{table}\" " +
            $"WHERE {col("source_entity")} = @src AND {col("source_id")} = @id " +
            $"AND {col("reversal_of")} IS NULL " +
            "AND \"workflow_state\" = 'Submitted' LIMIT 1");

        Param(command, "src", AccountingModule.SalesInvoice);
        Param(command, "id", invoiceId.ToString());

        var result = await command.ExecuteScalarAsync();
        return result is Guid id ? id : null;
    }

    /// <summary>
    /// Whether a reversal already exists. Cancelling twice should not double-reverse, which
    /// would leave the ledger mirroring the sale in the wrong direction.
    /// </summary>
    private async Task<bool> AlreadyReversedAsync(Guid entryId)
    {
        var (table, col) = await ResolverAsync(AccountingModule.JournalEntry);

        await using var command = Command(
            $"SELECT 1 FROM \"{table}\" WHERE {col("reversal_of")} = @id LIMIT 1");
        Param(command, "id", entryId.ToString());

        return await command.ExecuteScalarAsync() != null;
    }

    /// <summary>
    /// The period the reversal posts into: today's, because a reversal is a new event that
    /// happens when the cancellation happens. Posting it back into the original period would
    /// silently restate a month that may already have been reported on.
    /// </summary>
    private async Task<Guid?> FindReversalPeriodAsync()
    {
        var (table, col) = await ResolverAsync(AccountingModule.FiscalPeriod);

        await using var command = Command(
            $"SELECT \"id\" FROM \"{table}\" " +
            $"WHERE ({col("start_date")})::date <= @d AND ({col("end_date")})::date >= @d " +
            $"AND {col("status")} = 'Open' LIMIT 1");
        Param(command, "d", DateTime.UtcNow.Date);

        var result = await command.ExecuteScalarAsync();
        return result is Guid id ? id : null;
    }

    /// <summary>
    /// Writes the mirror image of the original entry: every debit becomes a credit and every
    /// credit a debit, for the same accounts and the same amounts.
    /// </summary>
    private async Task WriteReversalAsync(Guid originalId, Guid period)
    {
        var entry = await LoadEntityAsync(AccountingModule.JournalEntry);
        var line = await LoadEntityAsync(AccountingModule.JournalLine);

        var (_, entryCol) = await ResolverAsync(AccountingModule.JournalEntry);
        var (_, lineCol) = await ResolverAsync(AccountingModule.JournalLine);

        var narration = await ReadNarrationAsync(entry.TableName, entryCol, originalId);
        var lines = await ReadLinesAsync(line.TableName, lineCol, originalId);

        if (lines.Count == 0)
        {
            throw new InvalidOperationException(
                "The entry being reversed has no lines, which means the ledger is damaged. "
                + "Refusing rather than posting an empty reversal.");
        }

        var reversalId = Guid.NewGuid();

        var header = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["entry_date"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"),
            ["narration"] = $"Reversal of {narration}",
            ["period"] = period.ToString(),
            ["reversal_of"] = originalId.ToString()
        });

        await using (var command = Command(
            $"INSERT INTO \"{entry.TableName}\" " +
            "(\"id\", \"created_at\", \"modified_at\", \"workflow_state\", \"custom_data\") " +
            "VALUES (@id, @now, @now, 'Submitted', @data::jsonb)"))
        {
            Param(command, "id", reversalId);
            Param(command, "now", DateTime.UtcNow);
            Param(command, "data", header);
            await command.ExecuteNonQueryAsync();
        }

        var idx = 0;
        foreach (var source in lines)
        {
            // The swap that makes it a reversal.
            await InsertLineAsync(
                line.TableName, reversalId, idx++, source.Account,
                debit: source.Credit, credit: source.Debit,
                note: $"Reversal: {source.Note}");
        }
    }

    private async Task<string> ReadNarrationAsync(
        string table, Func<string, string> col, Guid entryId)
    {
        await using var command = Command(
            $"SELECT {col("narration")} FROM \"{table}\" WHERE \"id\" = @id");
        Param(command, "id", entryId);

        var result = await command.ExecuteScalarAsync();
        return result as string ?? "entry";
    }

    private record LineRow(Guid Account, decimal Debit, decimal Credit, string Note);

    private async Task<List<LineRow>> ReadLinesAsync(
        string table, Func<string, string> col, Guid entryId)
    {
        await using var command = Command(
            $"SELECT ({col("account")})::uuid, COALESCE({col("debit")}, 0), " +
            $"COALESCE({col("credit")}, 0), {col("line_note")} " +
            $"FROM \"{table}\" WHERE \"parent_id\" = @id ORDER BY \"idx\"");
        Param(command, "id", entryId);

        var rows = new List<LineRow>();
        await using var reader = await command.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            rows.Add(new LineRow(
                reader.GetGuid(0),
                reader.GetDecimal(1),
                reader.GetDecimal(2),
                reader.IsDBNull(3) ? "" : reader.GetString(3)));
        }

        return rows;
    }

    private async Task InsertLineAsync(
        string table, Guid parentId, int idx, Guid account, decimal debit, decimal credit, string note)
    {
        var data = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["account"] = account.ToString(),
            ["debit"] = debit,
            ["credit"] = credit,
            ["line_note"] = note
        });

        await using var command = Command(
            $"INSERT INTO \"{table}\" " +
            "(\"id\", \"created_at\", \"modified_at\", \"parent_id\", \"idx\", \"custom_data\") " +
            "VALUES (@id, @now, @now, @parent, @idx, @data::jsonb)");

        Param(command, "id", Guid.NewGuid());
        Param(command, "now", DateTime.UtcNow);
        Param(command, "parent", parentId);
        Param(command, "idx", idx);
        Param(command, "data", data);

        await command.ExecuteNonQueryAsync();
    }

    private async Task<EntityDefinition> LoadEntityAsync(string name) =>
        await _context.EntityDefinitions
            .Include(e => e.Fields).AsNoTracking()
            .FirstAsync(e => e.Name == name);

    private async Task<(string Table, Func<string, string> Col)> ResolverAsync(string entityName)
    {
        var entity = await LoadEntityAsync(entityName);
        var lookup = entity.Fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
        return (entity.TableName, field => ExpressionSqlCompiler.ResolveColumn(field, lookup));
    }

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
