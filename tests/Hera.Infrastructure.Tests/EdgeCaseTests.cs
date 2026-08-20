using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Hera.Infrastructure.Services;

namespace Hera.Infrastructure.Tests;

/// <summary>
/// Regressions for things found by stress-testing the running system. Each one was a case
/// where the API either lost data or blamed the server for a caller's mistake.
/// </summary>
public class EdgeCaseTests
{
    private static readonly EntityDefinition Contact = new()
    {
        Id = Guid.NewGuid(), Name = "contact", Label = "Contact", TableName = "ent_contact"
    };

    private static List<FieldDefinition> Fields() => new()
    {
        new FieldDefinition
        {
            FieldName = "first_name", Label = "First Name",
            FieldType = FieldType.Text, StorageMode = StorageMode.Column, InListView = true
        }
    };

    [Fact]
    public void An_update_without_if_match_stays_last_write_wins()
    {
        var (sql, _) = new QueryBuilder(Contact, Fields())
            .BuildUpdateQuery(Guid.NewGuid(), new Dictionary<string, object> { ["first_name"] = "A" });

        Assert.DoesNotContain("expected_modified_at", sql);
    }

    [Fact]
    public void An_update_with_if_match_is_restricted_to_the_version_that_was_read()
    {
        // Without this, two people editing the same record both succeed and the later write
        // silently discards the earlier one.
        var version = new DateTime(2026, 8, 20, 12, 0, 0, DateTimeKind.Utc);

        var (sql, parameters) = new QueryBuilder(Contact, Fields())
            .ExpectUnchangedSince(version)
            .BuildUpdateQuery(Guid.NewGuid(), new Dictionary<string, object> { ["first_name"] = "A" });

        Assert.Contains("\"modified_at\" = @expected_modified_at", sql);
        Assert.Equal(version, parameters["expected_modified_at"]);
    }

    [Fact]
    public void Reads_return_modified_at_so_a_caller_can_send_it_back()
    {
        var builder = new QueryBuilder(Contact, Fields());
        builder.SelectFields(null);

        var (sql, _) = builder.BuildSelectQuery();

        Assert.Contains("modified_at", sql);
    }

    [Fact]
    public void A_null_character_is_refused_before_it_reaches_the_database()
    {
        // Postgres rejects it with an encoding error that surfaces as a 500 quoting an SQL
        // state, which tells the caller nothing about what they sent.
        // Verbatim, so the escape survives into the JSON rather than being turned into a
        // raw NUL by the C# compiler, which the JSON reader would reject before the code
        // under test ever runs.
        var json = @"{""first_name"":""a\u0000b""}";

        var values = System.Text.Json.JsonSerializer
            .Deserialize<Dictionary<string, object>>(json)!;

        Assert.Throws<InvalidValueException>(() => JsonValueNormalizer.Normalize(values));
    }

    [Fact]
    public void An_ordinary_string_is_unaffected()
    {
        var values = System.Text.Json.JsonSerializer
            .Deserialize<Dictionary<string, object>>("{\"first_name\":\"日本語 🎉\"}")!;

        Assert.Equal("日本語 🎉", JsonValueNormalizer.Normalize(values)["first_name"]);
    }

    [Fact]
    public void A_malformed_cursor_is_a_client_error_not_a_silent_restart()
    {
        // Silently starting over is how a paging client loops forever on page one.
        Assert.Throws<InvalidValueException>(() => Cursor.TryDecode("not-base64!!"));
    }

    [Fact]
    public void An_absent_cursor_simply_means_the_first_page()
    {
        Assert.Null(Cursor.TryDecode(null));
        Assert.Null(Cursor.TryDecode(""));
    }

    [Fact]
    public void A_cursor_round_trips()
    {
        var values = new List<string?> { "Alice", null, "0198f2c1-0000-4000-8000-000000000000" };

        Assert.Equal(values, Cursor.TryDecode(Cursor.Encode(values)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(999999)]
    public void A_nonsense_page_size_is_clamped_rather_than_trusted(int requested)
    {
        var builder = new QueryBuilder(Contact, Fields()).Limit(requested);

        Assert.InRange(builder.EffectiveLimit, 1, QueryBuilder.MaxLimit);
    }

    [Fact]
    public void The_sort_always_ends_in_id_so_pagination_has_a_total_order()
    {
        // Without a tiebreaker, keyset paging skips or repeats rows whose sort values tie.
        var keys = new QueryBuilder(Contact, Fields())
            .Sort(new List<(string, bool)> { ("first_name", false) })
            .SortKeys;

        Assert.Equal("id", keys[^1].Field);
    }

    [Fact]
    public void A_deeply_nested_expression_does_not_take_the_process_down()
    {
        // The parser is recursive descent, so depth is stack depth.
        var expression = new string('(', 200) + "first_name == 'a'" + new string(')', 200);

        var ast = new ExpressionParser(expression).Parse();

        Assert.NotNull(ast);
    }

    [Fact]
    public void Concurrency_and_permission_predicates_both_apply_to_an_update()
    {
        // They combine rather than replace each other: a caller must both be allowed to
        // touch the row and be holding the version they read.
        var version = new DateTime(2026, 8, 20, 12, 0, 0, DateTimeKind.Utc);

        var (sql, _) = new QueryBuilder(Contact, Fields())
            .PermissionPredicate("(\"owner\" = @perm0_0)")
            .ExpectUnchangedSince(version)
            .BuildUpdateQuery(Guid.NewGuid(), new Dictionary<string, object> { ["first_name"] = "A" });

        Assert.Contains("owner", sql);
        Assert.Contains("expected_modified_at", sql);
    }
}
