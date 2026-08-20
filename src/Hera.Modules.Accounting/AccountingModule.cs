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
        if (await IsInstalledAsync()) return;

        var module = await EnsureModuleAsync();

        await CreateAccountAsync(module.Id);
        await CreateFiscalPeriodAsync(module.Id);
        await CreateJournalAsync(module.Id);
        await GrantDefaultPermissionsAsync();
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

        await Create(moduleId, "gl_account", "Account", isTree: true, displayField: null);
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
        await Field(entry, "lines", "Lines", FieldType.Table, options: "gl_entry_line",
            validation: "sum(lines.debit) == sum(lines.credit)");

        await _metadata.SetDisplayFieldAsync(await Load("gl_entry"), "narration");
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
