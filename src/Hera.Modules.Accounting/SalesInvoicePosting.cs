using System.Data.Common;
using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Modules.Accounting;

/// <summary>
/// Turns a submitted sales invoice into a ledger entry.
///
/// This is the point of an integrated ledger: the invoice is what a salesperson understands
/// and the journal entry is what an accountant understands, and they must describe the same
/// event. Posting automatically is what stops the two drifting apart — nobody has to remember
/// to write the entry, and nobody can write a different one.
///
/// The entry raised is the ordinary sales posting: the customer owes the money (debit
/// receivables) and the business earned it (credit revenue).
/// </summary>
public class SalesInvoicePosting : ITransitionEffect
{
    /// <summary>The accounts a sale posts to, found by code so no configuration is needed.</summary>
    public const string ReceivableCode = "1200";
    public const string RevenueCode = "4100";

    private readonly HeraDbContext _context;

    public SalesInvoicePosting(HeraDbContext context)
    {
        _context = context;
    }

    public bool AppliesTo(EntityDefinition entity, string action) =>
        entity.Name == AccountingModule.SalesInvoice
        && string.Equals(action, "submit", StringComparison.OrdinalIgnoreCase);

    public async Task ApplyAsync(EntityDefinition entity, Guid recordId)
    {
        var invoice = await ReadInvoiceAsync(recordId);
        if (invoice == null)
        {
            throw new InvalidOperationException("The invoice disappeared before it could be posted.");
        }

        if (invoice.Total <= 0)
        {
            // A zero-value invoice would produce a ledger entry that says nothing. Refusing is
            // better than writing an empty one, and the transaction rolls the submit back.
            throw new InvalidOperationException(
                "An invoice with no value cannot be posted to the ledger.");
        }

        var receivable = await FindAccountAsync(ReceivableCode);
        var revenue = await FindAccountAsync(RevenueCode);

        if (receivable == null || revenue == null)
        {
            throw new InvalidOperationException(
                $"The chart of accounts needs a receivable account ({ReceivableCode}) and a " +
                $"revenue account ({RevenueCode}) before invoices can be posted.");
        }

        var period = await FindPeriodForAsync(invoice.InvoiceDate);
        if (period == null)
        {
            throw new InvalidOperationException(
                $"No open fiscal period covers {invoice.InvoiceDate:yyyy-MM-dd}.");
        }

        await WriteEntryAsync(invoice, receivable.Value, revenue.Value, period.Value);
    }

    private record InvoiceRow(Guid Id, string Reference, DateTime InvoiceDate, decimal Total);

    private async Task<InvoiceRow?> ReadInvoiceAsync(Guid id)
    {
        var (table, col) = await ResolverAsync(AccountingModule.SalesInvoice);

        var sql = $"SELECT \"id\", {col("reference")}, ({col("invoice_date")})::date, " +
                  $"COALESCE({col("total")}, 0) FROM \"{table}\" WHERE \"id\" = @id";

        await using var command = Command(sql);
        Param(command, "id", id);

        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;

        return new InvoiceRow(
            reader.GetGuid(0),
            reader.IsDBNull(1) ? "" : reader.GetString(1),
            reader.GetDateTime(2),
            reader.GetDecimal(3));
    }

    private async Task<Guid?> FindAccountAsync(string code)
    {
        var (table, col) = await ResolverAsync(AccountingModule.Account);

        await using var command = Command(
            $"SELECT \"id\" FROM \"{table}\" WHERE {col("account_code")} = @code " +
            $"AND COALESCE({col("is_group")}, false) = false LIMIT 1");
        Param(command, "code", code);

        var result = await command.ExecuteScalarAsync();
        return result is Guid id ? id : null;
    }

    /// <summary>
    /// The open period containing the invoice's date. Posting into a period that does not
    /// cover the document's own date is how figures end up in the wrong month.
    /// </summary>
    private async Task<Guid?> FindPeriodForAsync(DateTime date)
    {
        var (table, col) = await ResolverAsync(AccountingModule.FiscalPeriod);

        await using var command = Command(
            $"SELECT \"id\" FROM \"{table}\" " +
            $"WHERE ({col("start_date")})::date <= @d AND ({col("end_date")})::date >= @d " +
            $"AND {col("status")} = 'Open' LIMIT 1");
        Param(command, "d", date.Date);

        var result = await command.ExecuteScalarAsync();
        return result is Guid id ? id : null;
    }

    /// <summary>
    /// Writes the journal entry directly, already submitted.
    ///
    /// It goes in posted rather than as a draft because it is not a document anyone should
    /// edit: it is the ledger's record of an invoice that has itself been submitted and locked.
    /// Correcting it means cancelling the invoice, not editing its entry.
    /// </summary>
    private async Task WriteEntryAsync(InvoiceRow invoice, Guid receivable, Guid revenue, Guid period)
    {
        var entry = await _context.EntityDefinitions
            .Include(e => e.Fields).AsNoTracking()
            .FirstAsync(e => e.Name == AccountingModule.JournalEntry);

        var line = await _context.EntityDefinitions
            .Include(e => e.Fields).AsNoTracking()
            .FirstAsync(e => e.Name == AccountingModule.JournalLine);

        var entryId = Guid.NewGuid();

        // Both entities are defined through MetadataService, so their fields live in JSONB.
        // Writing the blob directly keeps this honest about where the data actually goes.
        var header = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["entry_date"] = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
            ["narration"] = $"Sales invoice {invoice.Reference}",
            ["period"] = period.ToString(),
            // Provenance, so cancelling the invoice can find this entry to reverse without
            // reading the narration back as prose.
            ["source_entity"] = AccountingModule.SalesInvoice,
            ["source_id"] = invoice.Id.ToString()
        });

        await using (var command = Command(
            $"INSERT INTO \"{entry.TableName}\" " +
            "(\"id\", \"created_at\", \"modified_at\", \"workflow_state\", \"custom_data\") " +
            "VALUES (@id, @now, @now, 'Submitted', @data::jsonb)"))
        {
            Param(command, "id", entryId);
            Param(command, "now", DateTime.UtcNow);
            Param(command, "data", header);
            await command.ExecuteNonQueryAsync();
        }

        await InsertLineAsync(line.TableName, entryId, 0, receivable, invoice.Total, 0m,
            $"Receivable for {invoice.Reference}");
        await InsertLineAsync(line.TableName, entryId, 1, revenue, 0m, invoice.Total,
            $"Revenue for {invoice.Reference}");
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

    private async Task<(string Table, Func<string, string> Col)> ResolverAsync(string entityName)
    {
        var entity = await _context.EntityDefinitions
            .Include(e => e.Fields).AsNoTracking()
            .FirstAsync(e => e.Name == entityName);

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
