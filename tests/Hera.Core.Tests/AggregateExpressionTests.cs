using Hera.Core.Expressions;

namespace Hera.Core.Tests;

/// <summary>
/// Aggregates are how a parent asserts something about its own child rows — an invoice
/// total matching its lines, a journal entry's debits matching its credits. Without them
/// that whole class of rule has nowhere to live, since every other rule compares single
/// values.
/// </summary>
public class AggregateExpressionTests
{
    private static Expression Parse(string expression) => new ExpressionParser(expression).Parse();

    private static EvaluationScope Scope(
        Dictionary<string, object?> record,
        params (string Collection, List<Dictionary<string, object?>> Rows)[] children)
    {
        var map = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var (collection, rows) in children)
        {
            map[collection] = rows.Select(r => (IReadOnlyDictionary<string, object?>)r).ToList();
        }

        return new EvaluationScope { Record = record, Children = map };
    }

    private static List<Dictionary<string, object?>> Lines(params (decimal Debit, decimal Credit)[] rows) =>
        rows.Select(r => new Dictionary<string, object?>
        {
            ["debit"] = r.Debit,
            ["credit"] = r.Credit
        }).ToList();

    [Fact]
    public void Parses_a_sum_over_a_child_field()
    {
        var ast = Assert.IsType<AggregateExpression>(
            ((BinaryExpression)Parse("sum(lines.debit) == 0")).Left);

        Assert.Equal("sum", ast.Function);
        Assert.Equal("lines", ast.Collection);
        Assert.Equal("debit", ast.Field);
    }

    [Fact]
    public void Count_needs_no_field()
    {
        var ast = Assert.IsType<AggregateExpression>(
            ((BinaryExpression)Parse("count(lines) > 0")).Left);

        Assert.Equal("count", ast.Function);
        Assert.Null(ast.Field);
    }

    [Fact]
    public void Summing_a_whole_collection_is_rejected()
    {
        // sum(lines) has no meaning; count(lines) does.
        Assert.Throws<InvalidOperationException>(() => Parse("sum(lines) > 0"));
    }

    [Fact]
    public void A_field_named_like_a_function_is_still_a_field()
    {
        // Only a name followed by "(" is a call.
        var ast = Assert.IsType<BinaryExpression>(Parse("count == 3"));

        Assert.IsType<FieldExpression>(ast.Left);
    }

    [Fact]
    public void A_balanced_entry_satisfies_the_rule()
    {
        var scope = Scope(new Dictionary<string, object?>(), ("lines", Lines((100m, 0m), (0m, 100m))));

        Assert.True(ExpressionEvaluator.EvaluateBoolean(
            Parse("sum(lines.debit) == sum(lines.credit)"), scope));
    }

    [Fact]
    public void An_unbalanced_entry_fails_it()
    {
        var scope = Scope(new Dictionary<string, object?>(), ("lines", Lines((100m, 0m), (0m, 90m))));

        Assert.False(ExpressionEvaluator.EvaluateBoolean(
            Parse("sum(lines.debit) == sum(lines.credit)"), scope));
    }

    [Fact]
    public void Balance_holds_across_many_lines_including_fractional_amounts()
    {
        var scope = Scope(
            new Dictionary<string, object?>(),
            ("lines", Lines((33.33m, 0m), (33.33m, 0m), (33.34m, 0m), (0m, 100m))));

        Assert.True(ExpressionEvaluator.EvaluateBoolean(
            Parse("sum(lines.debit) == sum(lines.credit)"), scope));
    }

    [Fact]
    public void An_aggregate_can_be_compared_against_a_parent_field()
    {
        // The invoice-total case, which is the same shape as the ledger one.
        var scope = Scope(
            new Dictionary<string, object?> { ["total"] = 150m },
            ("items", new List<Dictionary<string, object?>>
            {
                new() { ["amount"] = 100m },
                new() { ["amount"] = 50m }
            }));

        Assert.True(ExpressionEvaluator.EvaluateBoolean(Parse("total == sum(items.amount)"), scope));
    }

    [Fact]
    public void An_empty_collection_sums_to_zero()
    {
        // Not null: an emptied grid must fail a total-matches-lines rule rather than pass it.
        var scope = Scope(
            new Dictionary<string, object?> { ["total"] = 150m },
            ("items", new List<Dictionary<string, object?>>()));

        Assert.False(ExpressionEvaluator.EvaluateBoolean(Parse("total == sum(items.amount)"), scope));
        Assert.True(ExpressionEvaluator.EvaluateBoolean(Parse("sum(items.amount) == 0"), scope));
    }

    [Fact]
    public void An_absent_collection_yields_null_so_the_rule_cannot_be_judged()
    {
        // Nothing was sent about this collection, which is different from it being empty.
        var scope = Scope(new Dictionary<string, object?> { ["total"] = 150m });

        Assert.False(ExpressionEvaluator.EvaluateBoolean(Parse("total == sum(items.amount)"), scope));
    }

    [Fact]
    public void Rows_missing_the_aggregated_field_are_skipped_rather_than_counted_as_zero()
    {
        var scope = Scope(
            new Dictionary<string, object?>(),
            ("items", new List<Dictionary<string, object?>>
            {
                new() { ["amount"] = 10m },
                new() { ["other"] = 99m },
                new() { ["amount"] = null }
            }));

        Assert.True(ExpressionEvaluator.EvaluateBoolean(Parse("sum(items.amount) == 10"), scope));
    }

    [Theory]
    [InlineData("min(items.amount) == 10", true)]
    [InlineData("max(items.amount) == 30", true)]
    [InlineData("avg(items.amount) == 20", true)]
    [InlineData("count(items) == 3", true)]
    public void The_other_aggregates(string expression, bool expected)
    {
        var scope = Scope(
            new Dictionary<string, object?>(),
            ("items", new List<Dictionary<string, object?>>
            {
                new() { ["amount"] = 10m },
                new() { ["amount"] = 20m },
                new() { ["amount"] = 30m }
            }));

        Assert.Equal(expected, ExpressionEvaluator.EvaluateBoolean(Parse(expression), scope));
    }

    [Fact]
    public void The_collection_is_what_a_rule_needs_present_not_the_child_field()
    {
        var referenced = ExpressionSqlCompiler.ReferencedFields(
            Parse("sum(lines.debit) == sum(lines.credit)"));

        Assert.Equal(new[] { "lines" }, referenced);
    }

    [Fact]
    public void An_aggregate_in_a_filter_is_refused_rather_than_half_compiled()
    {
        // Expressing this in SQL needs a correlated subquery. Rejecting is honest.
        var fields = new List<Hera.Core.Metadata.FieldDefinition>();
        var compiler = new ExpressionSqlCompiler(fields, new Dictionary<string, object>());

        var ex = Assert.Throws<ExpressionCompilationException>(
            () => compiler.Compile(Parse("sum(lines.debit) > 100")));

        Assert.Contains("validation rules only", ex.Message);
    }

    [Fact]
    public void A_stray_character_is_an_error_rather_than_being_dropped()
    {
        // It used to be discarded silently, so "a @@@ b" quietly became "a b".
        Assert.Throws<InvalidOperationException>(() => Parse("first_name @@@ 'x'"));
    }
}
