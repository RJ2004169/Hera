using Hera.Infrastructure;
using Hera.Infrastructure.Services;
using Hera.Core.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Hera.Modules.Accounting;

/// <summary>
/// Reports over the general ledger.
///
/// Separate from the generic data API because these are aggregations across entities rather
/// than reads of one, and because a trial balance answers a different question from
/// "list me some records".
/// </summary>
[ApiController]
[Route("api/accounting")]
[Authorize]
public class AccountingController : ControllerBase
{
    private readonly HeraDbContext _context;
    private readonly IPermissionService _permissions;
    private readonly GlPostingService _gl;
    private readonly FinancialStatements _statements;

    public AccountingController(
        HeraDbContext context,
        IPermissionService permissions,
        GlPostingService gl,
        FinancialStatements statements)
    {
        _context = context;
        _permissions = permissions;
        _gl = gl;
        _statements = statements;
    }

    private Guid? GetUserId()
    {
        var subject = User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                      ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(subject, out var userId) ? userId : null;
    }

    /// <summary>Reading the ledger requires being able to read ledger entries.</summary>
    private async Task<bool> CanReadLedgerAsync(Guid userId)
    {
        var access = await _permissions.GetAccessAsync(userId, "gl_entry");
        return access.Allows(PermissionType.Read);
    }

    private IActionResult Denied() => StatusCode(403, new { error = "Access denied" });

    /// <summary>
    /// GET /api/accounting/trial-balance — every posted line, grouped by account.
    ///
    /// The totals are the point: in correct books, total debits equal total credits exactly.
    /// The response states whether they do, rather than leaving the reader to add up columns.
    /// </summary>
    [HttpGet("trial-balance")]
    public async Task<IActionResult> TrialBalance([FromQuery] Guid? period = null)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanReadLedgerAsync(userId.Value)) return Denied();

        var rows = await _gl.GetTrialBalanceAsync(period);

        var totalDebit = rows.Sum(r => r.Debit);
        var totalCredit = rows.Sum(r => r.Credit);

        return Ok(new
        {
            period,
            rows = rows.Select(r => new
            {
                code = r.AccountCode,
                account = r.AccountName,
                type = r.AccountType,
                debit = r.Debit,
                credit = r.Credit
            }),
            totalDebit,
            totalCredit,
            balanced = totalDebit == totalCredit
        });
    }

    /// <summary>
    /// GET /api/accounting/integrity — sums every posted line in the system.
    ///
    /// A non-zero result is not a warning, it is an incident: something wrote to the ledger
    /// without going through the posting rules. Application validation only protects the
    /// paths that run through it, and this is the check that notices when something did not —
    /// a bug, a bulk import, or a hand-run UPDATE.
    /// </summary>
    [HttpGet("integrity")]
    public async Task<IActionResult> Integrity()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanReadLedgerAsync(userId.Value)) return Denied();

        var imbalance = await _gl.GetLedgerImbalanceAsync();

        return Ok(new
        {
            imbalance,
            healthy = imbalance == 0m,
            message = imbalance == 0m
                ? "Posted debits and credits agree."
                : "The ledger does not balance. Something wrote to it without going through "
                  + "the posting rules, which needs investigating rather than correcting."
        });
    }

    /// <summary>
    /// GET /api/accounting/chart — the Chart of Accounts as a tree.
    ///
    /// Assembled from flat rows rather than queried recursively: the whole chart is small and
    /// always read together, so one query plus an in-memory assembly beats a recursive query
    /// per branch.
    /// </summary>
    [HttpGet("chart")]
    public async Task<IActionResult> Chart()
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });

        var access = await _permissions.GetAccessAsync(userId.Value, "gl_account");
        if (!access.Allows(PermissionType.Read)) return Denied();

        var accounts = new List<AccountRow>();

        // Where each field lives is a metadata decision, so the columns are resolved rather
        // than assumed — an entity defined through the admin API keeps its fields in JSONB.
        var entity = await _context.EntityDefinitions
            .Include(e => e.Fields)
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Name == "gl_account");

        if (entity == null) return NotFound(new { error = "The accounting module is not installed." });

        var lookup = entity.Fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
        string Col(string field) => Hera.Core.Expressions.ExpressionSqlCompiler.ResolveColumn(field, lookup);

        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        using (var command = connection.CreateCommand())
        {
            command.CommandText =
                $"SELECT \"id\", \"parent_id\", {Col("account_code")}, {Col("account_name")}, " +
                $"{Col("account_type")}, COALESCE({Col("is_group")}, false) " +
                $"FROM \"{entity.TableName}\" ORDER BY {Col("account_code")}";

            using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                accounts.Add(new AccountRow(
                    reader.GetGuid(0),
                    reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetBoolean(5)));
            }
        }

        return Ok(new { chart = Assemble(accounts, null) });
    }

    private record AccountRow(
        Guid Id, Guid? ParentId, string Code, string Name, string Type, bool IsGroup);

    private static List<object> Assemble(List<AccountRow> all, Guid? parentId) =>
        all.Where(a => a.ParentId == parentId)
            .Select(a => (object)new
            {
                id = a.Id,
                code = a.Code,
                name = a.Name,
                type = a.Type,
                isGroup = a.IsGroup,
                children = Assemble(all, a.Id)
            })
            .ToList();

    /// <summary>
    /// GET /api/accounting/profit-and-loss — revenue less expenses over a period.
    ///
    /// Balances are presented sign-corrected, so revenue reads positive. The raw ledger figure
    /// for a credit-normal account is negative, and reporting it that way is the most common
    /// way a home-grown ledger produces statements that balance perfectly and read as nonsense.
    /// </summary>
    [HttpGet("profit-and-loss")]
    public async Task<IActionResult> ProfitAndLoss(
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanReadLedgerAsync(userId.Value)) return Denied();

        var (income, expenses, net) = await _statements.ProfitAndLossAsync(from, to);

        return Ok(new
        {
            from,
            to,
            income = income.Select(Present),
            expenses = expenses.Select(Present),
            totalIncome = income.Sum(l => l.Balance),
            totalExpenses = expenses.Sum(l => l.Balance),
            netProfit = net
        });
    }

    /// <summary>
    /// GET /api/accounting/balance-sheet — what is held, and who has a claim on it.
    ///
    /// Profit earned but not yet moved to retained earnings is added to the equity side; it
    /// belongs to the owners either way. Without it the statement never balances, and the gap
    /// is exactly the period's profit.
    /// </summary>
    [HttpGet("balance-sheet")]
    public async Task<IActionResult> BalanceSheet([FromQuery] DateTime? asAt = null)
    {
        var userId = GetUserId();
        if (userId == null) return Unauthorized(new { error = "User ID not found in token" });
        if (!await CanReadLedgerAsync(userId.Value)) return Denied();

        var (assets, liabilities, equity, retained, balances) =
            await _statements.BalanceSheetAsync(asAt);

        return Ok(new
        {
            asAt,
            assets = assets.Select(Present),
            liabilities = liabilities.Select(Present),
            equity = equity.Select(Present),
            totalAssets = assets.Sum(l => l.Balance),
            totalLiabilities = liabilities.Sum(l => l.Balance),
            totalEquity = equity.Sum(l => l.Balance) + retained,
            retainedProfit = retained,
            balances
        });
    }

    private static object Present(StatementLine line) => new
    {
        code = line.Code,
        account = line.Name,
        isGroup = line.IsGroup,
        balance = line.Balance,
        children = line.Children.Select(Present)
    };
}
