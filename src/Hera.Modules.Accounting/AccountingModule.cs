using Hera.Infrastructure;
using Hera.Core.Metadata;
using Hera.Core.Permissions;
using Hera.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace Hera.Modules.Accounting;

/// <summary>
/// The Accounting module, defined through the low-code layer rather than as hand-written
/// tables beside it.
///
/// Everything here goes through <see cref="MetadataService"/> — the same path the admin UI
/// uses. That is the point of the phase: if a general ledger cannot be expressed as metadata,
/// the platform's central claim is wrong, and it is better to discover that by trying than by
/// assuming. Anything the platform genuinely cannot express is called out in a comment rather
/// than quietly special-cased.
/// </summary>
public class AccountingModule
{
    public const string Account = "gl_account";
    public const string FiscalPeriod = "fiscal_period";
    public const string JournalEntry = "gl_entry";
    public const string JournalLine = "gl_entry_line";
    public const string SalesInvoice = "sales_invoice";
    public const string SalesInvoiceLine = "sales_invoice_line";

    private readonly HeraDbContext _context;
    private readonly MetadataService _metadata;

    public AccountingModule(HeraDbContext context, MetadataService metadata)
    {
        _context = context;
        _metadata = metadata;
    }

    public async Task<bool> IsInstalledAsync() =>
        await _context.EntityDefinitions.AnyAsync(e => e.Name == "gl_entry");

    public async Task InstallAsync()
    {
        if (await IsInstalledAsync())
        {
            await UpgradeAsync();
            return;
        }

        var module = await EnsureModuleAsync();

        await CreateAccountAsync(module.Id);
        await CreateFiscalPeriodAsync(module.Id);
        await CreateJournalAsync(module.Id);
        await CreateSalesInvoiceAsync(module.Id);
        await SeedStarterChartAsync();
        await SeedCurrentYearPeriodsAsync();
        await GrantDefaultPermissionsAsync();
    }

    /// <summary>
    /// Brings an already-installed module up to the current definition.
    ///
    /// A module that can only ever be installed fresh is a module that can never ship a second
    /// version. Fields added here are additive and stored in JSONB, so applying them to a
    /// populated database costs nothing and leaves existing rows valid.
    /// </summary>
    private async Task UpgradeAsync()
    {
        var entry = await Load(JournalEntry);

        await EnsureField(entry, "source_entity", "Source Type", FieldType.Data);
        await EnsureField(entry, "source_id", "Source Document", FieldType.Data);
        await EnsureField(entry, "reversal_of", "Reverses Entry", FieldType.Data);
        await EnsureField(entry, "is_adjustment", "Adjustment", FieldType.Check);
    }

    /// <summary>Adds a field only if it is not already defined, so upgrades can be re-run.</summary>
    private async Task EnsureField(
        EntityDefinition entity, string name, string label, FieldType type)
    {
        if (entity.Fields.Any(f => string.Equals(f.FieldName, name, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        await Field(entity, name, label, type);
    }

    /// <summary>
    /// The access a module expects out of the box. It belongs here rather than in the host's
    /// seed: a module that needs the application to know which permissions it requires is not
    /// really separable.
    ///
    /// Admin already holds everything across all entities. The User role gets day-to-day
    /// ledger work — read, create, and submit entries — but not cancel them, and not redefine
    /// the chart.
    /// </summary>
    private async Task GrantDefaultPermissionsAsync()
    {
        var userRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "User");
        if (userRole == null) return;

        var wanted = new Dictionary<string, PermissionType[]>
        {
            [JournalEntry] = new[]
            {
                PermissionType.Read, PermissionType.Write,
                PermissionType.Create, PermissionType.Submit
            },
            [SalesInvoice] = new[]
            {
                PermissionType.Read, PermissionType.Write,
                PermissionType.Create, PermissionType.Submit
            },
            [Account] = new[] { PermissionType.Read },
            [FiscalPeriod] = new[] { PermissionType.Read }
        };

        foreach (var (entityName, permissions) in wanted)
        {
            var entity = await _context.EntityDefinitions.FirstOrDefaultAsync(e => e.Name == entityName);
            if (entity == null) continue;

            foreach (var permission in permissions)
            {
                var exists = await _context.PermissionRules.AnyAsync(r =>
                    r.RoleId == userRole.Id
                    && r.EntityDefinitionId == entity.Id
                    && r.FieldDefinitionId == null
                    && r.PermissionType == permission);

                if (exists) continue;

                _context.PermissionRules.Add(new PermissionRule
                {
                    Id = Guid.NewGuid(),
                    RoleId = userRole.Id,
                    EntityDefinitionId = entity.Id,
                    PermissionType = permission,
                    CreatedAt = DateTime.UtcNow,
                    ModifiedAt = DateTime.UtcNow
                });
            }
        }

        await _context.SaveChangesAsync();
    }

    private async Task<Module> EnsureModuleAsync()
    {
        var existing = await _context.Modules.FirstOrDefaultAsync(m => m.Name == "accounting");
        if (existing != null) return existing;

        var module = new Module
        {
            Id = Guid.NewGuid(),
            Name = "accounting",
            Label = "Accounting",
            SortOrder = 10
        };
        _context.Modules.Add(module);
        await _context.SaveChangesAsync();
        return module;
    }

    /// <summary>
    /// The Chart of Accounts: a tree where groups organise and only leaves carry postings.
    /// </summary>
    private async Task CreateAccountAsync(Guid moduleId)
    {
        if (await _context.EntityDefinitions.AnyAsync(e => e.Name == "gl_account")) return;

        // "Ledger Account" rather than "Account": a CRM-style Account is one of the first
        // entities a user creates, and two nav items reading "Account" is worse for them than
        // a slightly longer name is for us.
        await Create(moduleId, "gl_account", "Ledger Account", isTree: true, displayField: null);
        var entity = await Load("gl_account");

        // A chart with two accounts sharing a code is not a chart. Enforced by the validator
        // rather than a database constraint, since JSONB-backed fields cannot carry UNIQUE.
        await Field(entity, "account_code", "Code", FieldType.Data,
            required: true, inList: true, unique: true);
        await Field(entity, "account_name", "Name", FieldType.Data, required: true, inList: true);
        await Field(entity, "account_type", "Type", FieldType.Select, required: true, inList: true,
            options: "Asset, Liability, Equity, Revenue, Expense");

        // Groups organise; only leaves may be posted to. The rule that enforces that lives
        // in GlPostingService, because it has to inspect the *linked* account's row and the
        // expression grammar has no way to reach through a Link. See ARCHITECTURE_NOTES.
        await Field(entity, "is_group", "Is Group", FieldType.Check, inList: true);

        await _metadata.SetDisplayFieldAsync(await Load("gl_account"), "account_name");
    }

    /// <summary>
    /// Fiscal periods. Posting is only allowed into an open one, which is how a closed set
    /// of books stays closed.
    /// </summary>
    private async Task CreateFiscalPeriodAsync(Guid moduleId)
    {
        if (await _context.EntityDefinitions.AnyAsync(e => e.Name == "fiscal_period")) return;

        await Create(moduleId, "fiscal_period", "Fiscal Period");
        var entity = await Load("fiscal_period");

        await Field(entity, "period_name", "Period", FieldType.Data, required: true, inList: true);
        await Field(entity, "start_date", "Starts", FieldType.Date, required: true, inList: true);
        await Field(entity, "end_date", "Ends", FieldType.Date, required: true, inList: true);

        // Open accepts postings. Soft-closed allows adjustments but not ordinary entries.
        // Closed accepts nothing — corrections become reversing entries in a later period.
        await Field(entity, "status", "Status", FieldType.Select, required: true, inList: true,
            options: "Open, SoftClosed, Closed");

        await _metadata.SetDisplayFieldAsync(await Load("fiscal_period"), "period_name");
    }

    /// <summary>
    /// The general ledger: a submittable header with its lines, where Submitted means posted
    /// and therefore immutable.
    /// </summary>
    private async Task CreateJournalAsync(Guid moduleId)
    {
        if (!await _context.EntityDefinitions.AnyAsync(e => e.Name == "gl_entry_line"))
        {
            await Create(moduleId, "gl_entry_line", "Ledger Line", isChildTable: true);
            var line = await Load("gl_entry_line");

            await Field(line, "account", "Account", FieldType.Link, required: true, inList: true,
                options: "gl_account");
            await Field(line, "debit", "Debit", FieldType.Currency, inList: true);
            await Field(line, "credit", "Credit", FieldType.Currency, inList: true);
            await Field(line, "line_note", "Note", FieldType.Data);
        }

        if (await _context.EntityDefinitions.AnyAsync(e => e.Name == "gl_entry")) return;

        // Submittable, so the workflow already gives us Draft → Submitted → Cancelled with
        // Submitted locked against edits. "Posted and immutable" is not new machinery here;
        // it is the document lifecycle the platform already enforces.
        await Create(moduleId, "gl_entry", "Journal Entry", isSubmittable: true);
        var entry = await Load("gl_entry");

        await Field(entry, "entry_date", "Date", FieldType.Date, required: true, inList: true);
        await Field(entry, "narration", "Narration", FieldType.Data, required: true, inList: true);
        await Field(entry, "period", "Period", FieldType.Link, required: true, inList: true,
            options: "fiscal_period");

        // The rule that makes it a ledger rather than a list. Expressed in the platform's own
        // validation language, so it is enforced on every write by the same machinery that
        // checks any other rule.
        // Where the entry came from. Without this the only trace of an entry's origin is its
        // narration text, and reversing a cancelled document would mean parsing prose to find
        // what to reverse.
        await Field(entry, "source_entity", "Source Type", FieldType.Data);
        await Field(entry, "source_id", "Source Document", FieldType.Data);

        // Set on a reversing entry, naming the entry it cancels out. Also what stops a
        // document being reversed twice.
        await Field(entry, "reversal_of", "Reverses Entry", FieldType.Data);

        // What makes a soft-closed period usable: the corrections found while reviewing a
        // month can still be posted into it, while ordinary entries cannot. Restrict who may
        // set this with a field-level permission rather than trusting everyone.
        await Field(entry, "is_adjustment", "Adjustment", FieldType.Check);

        await Field(entry, "lines", "Lines", FieldType.Table, options: "gl_entry_line",
            validation: "sum(lines.debit) == sum(lines.credit)");

        await _metadata.SetDisplayFieldAsync(await Load("gl_entry"), "narration");
    }

    /// <summary>
    /// A sales invoice: what a salesperson understands. Submitting it raises the ledger entry
    /// an accountant understands, so the two can never describe different events.
    /// </summary>
    private async Task CreateSalesInvoiceAsync(Guid moduleId)
    {
        if (await _context.EntityDefinitions.AnyAsync(e => e.Name == SalesInvoiceLine)) return;

        await Create(moduleId, SalesInvoiceLine, "Invoice Line", isChildTable: true);
        var line = await Load(SalesInvoiceLine);
        await Field(line, "description", "Description", FieldType.Data, required: true, inList: true);
        await Field(line, "quantity", "Qty", FieldType.Float, required: true, inList: true,
            validation: "quantity > 0");
        await Field(line, "rate", "Rate", FieldType.Currency, required: true, inList: true);

        await Create(moduleId, SalesInvoice, "Sales Invoice", isSubmittable: true);
        var invoice = await Load(SalesInvoice);

        await Field(invoice, "reference", "Reference", FieldType.Data,
            required: true, inList: true, unique: true);
        await Field(invoice, "customer", "Customer", FieldType.Link,
            required: true, inList: true, options: "contact");
        await Field(invoice, "invoice_date", "Date", FieldType.Date, required: true, inList: true);
        await Field(invoice, "total", "Total", FieldType.Currency, required: true, inList: true);

        // The total has to agree with the lines, or the ledger entry raised from it would
        // record a different amount than the document shows.
        await Field(invoice, "lines", "Lines", FieldType.Table, options: SalesInvoiceLine,
            validation: "total == sum(lines.rate)");

        await _metadata.SetDisplayFieldAsync(await Load(SalesInvoice), "reference");
    }

    /// <summary>
    /// A minimal chart, so the module is usable on first run and invoice posting has the
    /// accounts it looks for. Real deployments replace this; nothing depends on the specific
    /// names beyond the two codes SalesInvoicePosting resolves.
    /// </summary>
    private async Task SeedStarterChartAsync()
    {
        var entity = await Load(Account);
        if (await AnyRowsAsync(entity.TableName)) return;

        var assets = await InsertAccountAsync(entity, "1000", "Assets", "Asset", true, null);
        await InsertAccountAsync(entity, "1100", "Bank", "Asset", false, assets);
        await InsertAccountAsync(entity, SalesInvoicePosting.ReceivableCode,
            "Accounts Receivable", "Asset", false, assets);

        var liabilities = await InsertAccountAsync(entity, "2000", "Liabilities", "Liability", true, null);
        await InsertAccountAsync(entity, "2100", "Accounts Payable", "Liability", false, liabilities);

        await InsertAccountAsync(entity, "3000", "Equity", "Equity", true, null);

        var income = await InsertAccountAsync(entity, "4000", "Income", "Revenue", true, null);
        await InsertAccountAsync(entity, SalesInvoicePosting.RevenueCode, "Sales", "Revenue", false, income);

        var expenses = await InsertAccountAsync(entity, "5000", "Expenses", "Expense", true, null);
        await InsertAccountAsync(entity, "5100", "Rent", "Expense", false, expenses);
    }

    /// <summary>
    /// Twelve monthly periods for the current calendar year, all open.
    ///
    /// Without this a fresh install has a chart of accounts and no period, and every posting
    /// is refused with "no open fiscal period" — the module looks broken on first use when it
    /// is merely unconfigured. Monthly rather than annual because closing a month is the unit
    /// of control people actually want, and periods cannot be split once entries reference them.
    ///
    /// A calendar year is a guess: deployments on a different financial year replace these.
    /// It is a better guess than nothing, and the seed only runs when no periods exist at all.
    /// </summary>
    private async Task SeedCurrentYearPeriodsAsync()
    {
        var entity = await Load(FiscalPeriod);
        if (await AnyRowsAsync(entity.TableName)) return;

        var year = DateTime.UtcNow.Year;

        for (var month = 1; month <= 12; month++)
        {
            var start = new DateTime(year, month, 1);
            var end = start.AddMonths(1).AddDays(-1);

            // Invariant culture: the month name is an identifier people type into filters and
            // reports, and it should not depend on the locale of whichever machine ran the seed.
            await InsertPeriodAsync(
                entity,
                start.ToString("MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
                start,
                end);
        }
    }

    private async Task InsertPeriodAsync(
        EntityDefinition entity, string name, DateTime start, DateTime end)
    {
        var data = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["period_name"] = name,
            ["start_date"] = start.ToString("yyyy-MM-dd"),
            ["end_date"] = end.ToString("yyyy-MM-dd"),
            ["status"] = "Open"
        });

        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText =
            $"INSERT INTO \"{entity.TableName}\" " +
            "(\"id\", \"created_at\", \"modified_at\", \"custom_data\") " +
            "VALUES (@id, @now, @now, @data::jsonb)";

        foreach (var (n, v) in new (string, object?)[]
                 { ("id", Guid.NewGuid()), ("now", DateTime.UtcNow), ("data", data) })
        {
            var p = command.CreateParameter();
            p.ParameterName = n;
            p.Value = v ?? DBNull.Value;
            command.Parameters.Add(p);
        }

        await command.ExecuteNonQueryAsync();
    }

    private async Task<bool> AnyRowsAsync(string table)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT 1 FROM \"{table}\" LIMIT 1";
        return await command.ExecuteScalarAsync() != null;
    }

    private async Task<Guid> InsertAccountAsync(
        EntityDefinition entity, string code, string name, string type, bool isGroup, Guid? parent)
    {
        var id = Guid.NewGuid();
        var data = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["account_code"] = code,
            ["account_name"] = name,
            ["account_type"] = type,
            ["is_group"] = isGroup
        });

        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync();

        using var command = connection.CreateCommand();
        command.CommandText =
            $"INSERT INTO \"{entity.TableName}\" " +
            "(\"id\", \"created_at\", \"modified_at\", \"parent_id\", \"custom_data\") " +
            "VALUES (@id, @now, @now, @parent, @data::jsonb)";

        foreach (var (n, v) in new (string, object?)[]
                 { ("id", id), ("now", DateTime.UtcNow), ("parent", parent), ("data", data) })
        {
            var p = command.CreateParameter();
            p.ParameterName = n;
            p.Value = v ?? DBNull.Value;
            command.Parameters.Add(p);
        }

        await command.ExecuteNonQueryAsync();
        return id;
    }

    // ---------------------------------------------------------------------------------
    // Thin wrappers so the definitions above read as declarations rather than plumbing.
    // ---------------------------------------------------------------------------------

    private async Task Create(
        Guid moduleId,
        string name,
        string label,
        bool isSubmittable = false,
        bool isChildTable = false,
        bool isTree = false,
        string? displayField = null)
    {
        var result = await _metadata.CreateEntityAsync(
            name, label, moduleId, isSubmittable, isChildTable, isTree, displayField);

        if (!result.Success)
        {
            throw new InvalidOperationException($"Could not create '{name}': {result.Error}");
        }
    }

    private async Task<EntityDefinition> Load(string name) =>
        await _context.EntityDefinitions
            .Include(e => e.Fields)
            .FirstAsync(e => e.Name == name);

    private async Task Field(
        EntityDefinition entity,
        string name,
        string label,
        FieldType type,
        bool required = false,
        bool inList = false,
        string? options = null,
        string? validation = null,
        string? dependsOn = null,
        FieldFormat format = FieldFormat.None,
        bool unique = false)
    {
        var result = await _metadata.AddFieldAsync(
            entity, name, label, type, required, inList, options, validation, dependsOn,
            format, unique);

        if (!result.Success)
        {
            throw new InvalidOperationException(
                $"Could not add '{name}' to '{entity.Name}': {result.Error}");
        }
    }
}
