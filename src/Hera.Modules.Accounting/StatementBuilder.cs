namespace Hera.Modules.Accounting;

/// <summary>One account as read from the chart, before balances are attached.</summary>
public record AccountNode(Guid Id, Guid? ParentId, string Code, string Name, string Type, bool IsGroup);

/// <summary>
/// Turns a flat chart plus raw ledger totals into the tree a statement presents.
///
/// This is separated from <see cref="FinancialStatements"/> because it is the part that can be
/// wrong in ways a database cannot tell you about: a sign flipped, a child counted twice, a
/// subtotal that excludes its own account. Those are arithmetic mistakes, and arithmetic is
/// worth testing without a Postgres container in the way.
/// </summary>
public static class StatementBuilder
{
    /// <summary>
    /// Which side of the ledger increases an account of this type.
    ///
    /// Assets and expenses grow with debits; liabilities, equity, and revenue grow with
    /// credits. Without this, revenue reads as a negative number and every statement looks
    /// inside out — the most common way a home-grown ledger reports nonsense while balancing
    /// perfectly, because the balancing check passes either way.
    /// </summary>
    public static bool IsDebitNormal(string accountType) =>
        accountType is "Asset" or "Expense";

    /// <summary>
    /// Assembles the roots of the chart with every balance rolled up into its ancestors.
    /// </summary>
    /// <param name="accounts">Every account, in any order.</param>
    /// <param name="rawBalances">Debit minus credit per account, straight from the ledger.</param>
    public static List<StatementLine> Build(
        IReadOnlyCollection<AccountNode> accounts,
        IReadOnlyDictionary<Guid, decimal> rawBalances)
    {
        var known = accounts.Select(a => a.Id).ToHashSet();

        // An account whose parent is not in the chart would otherwise land in a bucket the
        // walk never visits, and disappear from the statement along with its balance — which
        // then stops balancing for no visible reason. Damaged data should be visible, so it
        // is treated as a root rather than dropped.
        var byParent = accounts
            .GroupBy(a => a.ParentId is { } p && known.Contains(p) ? p : Guid.Empty)
            .ToDictionary(g => g.Key, g => g.ToList());

        return Assemble(byParent, Guid.Empty, rawBalances);
    }

    private static List<StatementLine> Assemble(
        Dictionary<Guid, List<AccountNode>> byParent,
        Guid parentId,
        IReadOnlyDictionary<Guid, decimal> rawBalances)
    {
        if (!byParent.TryGetValue(parentId, out var rows))
        {
            return new List<StatementLine>();
        }

        var lines = new List<StatementLine>();

        foreach (var row in rows.OrderBy(r => r.Code, StringComparer.Ordinal))
        {
            var children = Assemble(byParent, row.Id, rawBalances);

            var raw = rawBalances.TryGetValue(row.Id, out var value) ? value : 0m;
            var own = IsDebitNormal(row.Type) ? raw : -raw;

            // A group's total is its children plus anything posted to the group itself. That
            // last part should normally be zero, but silently dropping it would hide a
            // posting rather than reveal it.
            lines.Add(new StatementLine(
                row.Id, row.Code, row.Name, row.Type, row.IsGroup,
                own,
                own + children.Sum(c => c.Balance),
                children));
        }

        return lines;
    }
}
