using Hera.Core.Metadata;
using Hera.Infrastructure.Services;

namespace Hera.Infrastructure.Tests;

/// <summary>
/// The three metadata additions that replaced guesses with declarations: a tree's shape,
/// which field names a record, and what shape a text value must take.
/// </summary>
public class MetadataAdditionsTests
{
    private static readonly EntityDefinition Account = new()
    {
        Id = Guid.NewGuid(), Name = "account", Label = "Account",
        TableName = "ent_account", IsTree = true
    };

    private static readonly EntityDefinition Contact = new()
    {
        Id = Guid.NewGuid(), Name = "contact", Label = "Contact", TableName = "ent_contact"
    };

    private static List<FieldDefinition> AccountFields() => new()
    {
        new FieldDefinition
        {
            FieldName = "account_name", Label = "Account Name",
            FieldType = FieldType.Data, StorageMode = StorageMode.Column, InListView = true
        }
    };

    [Fact]
    public void A_tree_record_carries_its_parent_on_read()
    {
        // Its place in the hierarchy is part of the record, not metadata about it.
        var builder = new QueryBuilder(Account, AccountFields());
        builder.SelectFields(null);

        var (sql, _) = builder.BuildSelectQuery();

        Assert.Contains("parent_id", sql);
    }

    [Fact]
    public void A_flat_entity_has_no_parent_column_to_select()
    {
        var builder = new QueryBuilder(Contact, new List<FieldDefinition>
        {
            new()
            {
                FieldName = "first_name", Label = "First Name",
                FieldType = FieldType.Data, StorageMode = StorageMode.Column, InListView = true
            }
        });
        builder.SelectFields(null);

        var (sql, _) = builder.BuildSelectQuery();

        Assert.DoesNotContain("parent_id", sql);
    }

    [Fact]
    public void A_parent_can_be_set_on_insert()
    {
        var parent = Guid.NewGuid();

        var (sql, parameters) = new QueryBuilder(Account, AccountFields())
            .BuildInsertQuery(new Dictionary<string, object>
            {
                ["account_name"] = "Bank",
                ["parent_id"] = parent.ToString()
            });

        Assert.Contains("parent_id", sql);
        Assert.Equal(parent, parameters["parent_id"]);
    }

    [Fact]
    public void A_record_can_be_moved_to_the_top_level()
    {
        // An explicit null is a legitimate request, not a missing value.
        var (sql, parameters) = new QueryBuilder(Account, AccountFields())
            .BuildUpdateQuery(Guid.NewGuid(), new Dictionary<string, object>
            {
                ["parent_id"] = DBNull.Value
            });

        Assert.Contains("\"parent_id\" = @parent_id", sql);
        Assert.Equal(DBNull.Value, parameters["parent_id"]);
    }

    [Fact]
    public void A_parent_that_is_not_a_record_id_is_rejected()
    {
        Assert.Throws<Hera.Core.Expressions.ExpressionCompilationException>(
            () => new QueryBuilder(Account, AccountFields())
                .BuildInsertQuery(new Dictionary<string, object> { ["parent_id"] = "not-a-guid" }));
    }

    [Theory]
    [InlineData("someone@example.com", true)]
    [InlineData("first.last@sub.example.co.uk", true)]
    [InlineData("not-an-email", false)]
    [InlineData("missing@domain", false)]
    [InlineData("@example.com", false)]
    [InlineData("spaces in@example.com", false)]
    public void Email_format_is_enforced_from_the_declaration_not_the_field_name(
        string value, bool expectedValid)
    {
        // The field is deliberately not called "email", since the point is that the format
        // is declared rather than inferred from naming.
        var field = new FieldDefinition
        {
            FieldName = "primary_contact", Label = "Primary Contact",
            FieldType = FieldType.Data, Format = FieldFormat.Email
        };

        Assert.Equal(expectedValid, IsValid(field, value));
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://example.com/path", true)]
    [InlineData("example.com", false)]
    [InlineData("ftp://example.com", false)]
    public void Url_format(string value, bool expectedValid)
    {
        var field = new FieldDefinition
        {
            FieldName = "website", Label = "Website",
            FieldType = FieldType.Data, Format = FieldFormat.Url
        };

        Assert.Equal(expectedValid, IsValid(field, value));
    }

    [Fact]
    public void A_field_with_no_declared_format_accepts_anything()
    {
        var field = new FieldDefinition
        {
            FieldName = "email", Label = "Email",
            FieldType = FieldType.Data, Format = FieldFormat.None
        };

        // Named "email" but not declared as one, so nothing is inferred from the name.
        Assert.True(IsValid(field, "whatever"));
    }

    /// <summary>Reaches the private format check, which needs no database.</summary>
    private static bool IsValid(FieldDefinition field, object value)
    {
        var method = typeof(RecordValidator).GetMethod(
            "CheckFormat",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        Assert.NotNull(method);
        return method!.Invoke(null, new[] { field, value }) is null;
    }
}
