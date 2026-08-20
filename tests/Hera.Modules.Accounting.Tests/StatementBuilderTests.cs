using Hera.Modules.Accounting;

namespace Hera.Modules.Accounting.Tests;

/// <summary>
/// The arithmetic behind the Profit and Loss and Balance Sheet.
///
/// These are the mistakes a balanced ledger cannot catch for you: the books can be perfectly
/// consistent and the statements still read as nonsense if a sign is inverted or a subtotal
/// misses a branch.
/// </summary>
public class StatementBuilderTests
{
    private static readonly Guid Assets = Guid.NewGuid();
    private static readonly Guid Bank = Guid.NewGuid();
    private static readonly Guid Receivable = Guid.NewGuid();
    private static readonly Guid Income = Guid.NewGuid();
    private static readonly Guid Sales = Guid.NewGuid();

    private static List<AccountNode> Chart() => new()
    {
        new(Assets, null, "1000", "Assets", "Asset", true),
        new(Bank, Assets, "1100", "Bank", "Asset", false),
        new(Receivable, Assets, "1200", "Accounts Receivable", "Asset", false),
        new(Income, null, "4000", "Income", "Revenue", true),
        new(Sales, Income, "4100", "Sales", "Revenue", false),
    };

    private static StatementLine Find(List<StatementLine> roots, string code)
    {
        foreach (var line in roots)
        {
            if (line.Code == code) return line;
            var nested = Find(line.Children, code);
            if (nested != null) return nested;
        }

        return null!;
    }

    [Fact]
    public void DebitNormalAccountsKeepTheirSign()
    {
        // A debit balance on an asset means the asset is held, so it reads positive.
        var result = StatementBuilder.Build(Chart(), new Dictionary<Guid, decimal> { [Bank] = 300m });

        Assert.Equal(300m, Find(result, "1100").Balance);
    }

    [Fact]
    public void CreditNormalAccountsAreFlippedSoRevenueReadsPositive()
    {
        // Revenue is stored as a credit, which is negative in raw debit-minus-credit terms.
        // Presenting that unflipped is the classic inside-out P&L.
        var result = StatementBuilder.Build(Chart(), new Dictionary<Guid, decimal> { [Sales] = -500m });

        Assert.Equal(500m, Find(result, "4100").Balance);
    }

    [Fact]
    public void GroupTotalsIncludeEveryChild()
    {
        var result = StatementBuilder.Build(Chart(), new Dictionary<Guid, decimal>
        {
            [Bank] = 300m,
            [Receivable] = 200m,
        });

        Assert.Equal(500m, Find(result, "1000").Balance);
    }

    [Fact]
    public void AGroupsOwnPostingsAreCountedRatherThanDropped()
    {
        // Posting straight to a group is a mistake, but a statement that silently omitted it
        // would hide the mistake instead of showing it — and stop balancing for no visible reason.
        var result = StatementBuilder.Build(Chart(), new Dictionary<Guid, decimal>
        {
            [Assets] = 50m,
            [Bank] = 300m,
        });

        var group = Find(result, "1000");

        Assert.Equal(50m, group.OwnBalance);
        Assert.Equal(350m, group.Balance);
    }

    [Fact]
    public void AccountsWithNoPostingsReadAsZeroRatherThanVanishing()
    {
        // An account absent from a statement looks like it does not exist; one showing zero
        // says the balance was genuinely nil.
        var result = StatementBuilder.Build(Chart(), new Dictionary<Guid, decimal>());

        Assert.Equal(0m, Find(result, "1200").Balance);
        Assert.Equal(0m, Find(result, "1000").Balance);
    }

    [Fact]
    public void RootsAreOrderedByAccountCode()
    {
        var result = StatementBuilder.Build(Chart(), new Dictionary<Guid, decimal>());

        Assert.Equal(new[] { "1000", "4000" }, result.Select(r => r.Code).ToArray());
        Assert.Equal(new[] { "1100", "1200" }, Find(result, "1000").Children.Select(c => c.Code).ToArray());
    }

    [Theory]
    [InlineData("Asset", true)]
    [InlineData("Expense", true)]
    [InlineData("Liability", false)]
    [InlineData("Equity", false)]
    [InlineData("Revenue", false)]
    public void EachAccountTypeHasTheConventionalNormalSide(string type, bool debitNormal)
    {
        Assert.Equal(debitNormal, StatementBuilder.IsDebitNormal(type));
    }

    [Fact]
    public void AnAccountWhoseParentIsMissingIsNotSilentlyLost()
    {
        // A dangling parent means the chart is damaged. Dropping the account would make money
        // disappear from the statement, so it surfaces at the root instead.
        var orphanParent = Guid.NewGuid();
        var orphan = Guid.NewGuid();

        var chart = Chart();
        chart.Add(new AccountNode(orphan, orphanParent, "9999", "Orphan", "Asset", false));

        var result = StatementBuilder.Build(chart, new Dictionary<Guid, decimal> { [orphan] = 42m });

        var surfaced = Assert.Single(result, r => r.Code == "9999");
        Assert.Equal(42m, surfaced.Balance);

        // The whole chart's worth of assets must still add up, damage included.
        Assert.Equal(42m, result.Where(r => r.Type == "Asset").Sum(r => r.Balance));
    }
}
