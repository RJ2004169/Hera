using Hera.Core.Expressions;

namespace Hera.Core.Tests;

/// <summary>
/// The evaluator and the SQL compiler consume the same AST, so a rule must mean the same
/// thing whether it runs in memory at save time or as a WHERE clause in the database.
/// These tests pin the cases where "obvious" answers differ between the two worlds —
/// nulls, and numbers that look like strings.
/// </summary>
public class ExpressionEvaluatorTests
{
    private static bool Eval(string expression, Dictionary<string, object?> record) =>
        ExpressionEvaluator.EvaluateBoolean(new ExpressionParser(expression).Parse(), record);

    [Fact]
    public void String_equality()
    {
        Assert.True(Eval("name == 'Jane'", new() { ["name"] = "Jane" }));
        Assert.False(Eval("name == 'Jane'", new() { ["name"] = "John" }));
    }

    [Fact]
    public void Numbers_compare_numerically_even_when_stored_as_text()
    {
        // A string comparison would say "9" > "10", which is the bug this guards.
        Assert.True(Eval("qty > 10", new() { ["qty"] = "90" }));
        Assert.False(Eval("qty > 10", new() { ["qty"] = "9" }));
    }

    [Fact]
    public void Decimal_and_double_compare_equal_across_types()
    {
        Assert.True(Eval("total >= 100", new() { ["total"] = 100.0m }));
        Assert.True(Eval("total >= 100", new() { ["total"] = 100.0d }));
    }

    [Theory]
    [InlineData("qty == 5", true)]
    [InlineData("qty != 5", false)]
    [InlineData("qty > 4", true)]
    [InlineData("qty < 4", false)]
    [InlineData("qty >= 5", true)]
    [InlineData("qty <= 4", false)]
    public void Operators(string expression, bool expected)
    {
        Assert.Equal(expected, Eval(expression, new() { ["qty"] = 5 }));
    }

    [Fact]
    public void And_requires_both_sides()
    {
        var record = new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2 };

        Assert.True(Eval("a == 1 and b == 2", record));
        Assert.False(Eval("a == 1 and b == 3", record));
    }

    [Fact]
    public void Or_requires_either_side()
    {
        var record = new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2 };

        Assert.True(Eval("a == 9 or b == 2", record));
        Assert.False(Eval("a == 9 or b == 9", record));
    }

    [Fact]
    public void Parentheses_group()
    {
        var record = new Dictionary<string, object?> { ["a"] = 1, ["b"] = 2, ["c"] = 3 };

        Assert.True(Eval("(a == 9 or b == 2) and c == 3", record));
        Assert.False(Eval("(a == 9 or b == 9) and c == 3", record));
    }

    [Fact]
    public void A_missing_field_fails_every_comparison_except_inequality()
    {
        // Matches SQL's three-valued logic, so a rule behaves the same in either engine.
        var empty = new Dictionary<string, object?>();

        Assert.False(Eval("missing == 'x'", empty));
        Assert.False(Eval("missing > 5", empty));
        Assert.True(Eval("missing != 'x'", empty));
    }

    [Fact]
    public void Null_and_DbNull_are_both_absent()
    {
        Assert.False(Eval("name == 'x'", new() { ["name"] = null }));
        Assert.False(Eval("name == 'x'", new() { ["name"] = DBNull.Value }));
    }

    [Fact]
    public void Dates_compare_chronologically_not_lexically()
    {
        var record = new Dictionary<string, object?> { ["due"] = new DateTime(2026, 2, 1) };

        Assert.True(Eval("due > '2026-01-15'", record));
        Assert.False(Eval("due > '2026-03-01'", record));
    }

    [Fact]
    public void Booleans_compare()
    {
        Assert.True(Eval("active == 'true'", new() { ["active"] = true }));
        Assert.False(Eval("active == 'true'", new() { ["active"] = false }));
    }

    [Fact]
    public void Range_rules_of_the_kind_a_field_would_carry()
    {
        var rule = "discount >= 0 and discount <= 100";

        Assert.True(Eval(rule, new() { ["discount"] = 50 }));
        Assert.False(Eval(rule, new() { ["discount"] = 150 }));
        Assert.False(Eval(rule, new() { ["discount"] = -1 }));
    }

    [Fact]
    public void Context_variables_shadow_record_fields()
    {
        var userId = Guid.NewGuid();
        var ast = new ExpressionParser("owner == current_user").Parse();

        var result = ExpressionEvaluator.EvaluateBoolean(
            ast,
            new Dictionary<string, object?> { ["owner"] = userId.ToString() },
            new Dictionary<string, object?> { ["current_user"] = userId.ToString() });

        Assert.True(result);
    }
}
