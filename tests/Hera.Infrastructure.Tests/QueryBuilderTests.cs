using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Hera.Infrastructure.Services;

namespace Hera.Infrastructure.Tests;

/// <summary>
/// Focused on the two things that are easy to get wrong once Table and Link fields exist:
/// a Table field has no column anywhere, and values arriving from JSON have to reach the
/// driver as the CLR type their column expects.
/// </summary>
public class QueryBuilderTests
{
    private static readonly EntityDefinition Invoice = new()
    {
        Id = Guid.NewGuid(), Name = "invoice", Label = "Invoice", TableName = "ent_invoice"
    };

    private static List<FieldDefinition> Fields() => new()
    {
        new FieldDefinition
        {
            FieldName = "reference", Label = "Reference",
            FieldType = FieldType.Data, StorageMode = StorageMode.Column, InListView = true
        },
        new FieldDefinition
        {
            FieldName = "customer", Label = "Customer",
            FieldType = FieldType.Link, StorageMode = StorageMode.Column,
            Options = "contact", InListView = true
        },
        new FieldDefinition
        {
            FieldName = "total", Label = "Total",
            FieldType = FieldType.Currency, StorageMode = StorageMode.Column,
            Precision = 2, InListView = true
        },
        new FieldDefinition
        {
            FieldName = "items", Label = "Items",
            FieldType = FieldType.Table, StorageMode = StorageMode.Column,
            Options = "invoice_item", InListView = true
        }
    };

    private static QueryBuilder Builder() => new(Invoice, Fields());

    [Fact]
    public void Table_field_gets_no_column_on_insert()
    {
        var (sql, parameters) = Builder().BuildInsertQuery(new Dictionary<string, object>
        {
            ["reference"] = "INV-001",
            ["items"] = new List<object>()
        });

        Assert.DoesNotContain("items", sql);
        Assert.DoesNotContain("@items", parameters.Keys);
    }

    [Fact]
    public void Table_field_gets_no_column_on_update()
    {
        var (sql, _) = Builder().BuildUpdateQuery(Guid.NewGuid(), new Dictionary<string, object>
        {
            ["reference"] = "INV-001",
            ["items"] = new List<object>()
        });

        Assert.DoesNotContain("items", sql);
    }

    [Fact]
    public void Table_field_is_left_out_of_the_select_list()
    {
        // It is InListView, so only the type keeps it out.
        var builder = Builder();
        builder.SelectFields(null);
        var (sql, _) = builder.BuildSelectQuery();

        Assert.DoesNotContain("items", sql);
        Assert.Contains("reference", sql);
    }

    [Fact]
    public void Explicitly_requesting_a_table_field_still_selects_no_column_for_it()
    {
        var builder = Builder();
        builder.SelectFields(new List<string> { "reference", "items" });
        var (sql, _) = builder.BuildSelectQuery();

        Assert.DoesNotContain("items", sql);
    }

    [Fact]
    public void Filtering_on_a_table_field_is_rejected()
    {
        var ex = Assert.Throws<ExpressionCompilationException>(
            () => Builder().Filter("items == 'x'"));

        Assert.Contains("child table", ex.Message);
    }

    [Fact]
    public void Sorting_on_a_table_field_is_rejected()
    {
        Assert.Throws<ExpressionCompilationException>(
            () => Builder().Sort(new List<(string, bool)> { ("items", false) }));
    }

    [Fact]
    public void Link_value_is_bound_as_a_guid_not_a_string()
    {
        // JSON has no uuid type, so a Link always arrives as a string. Binding it as text
        // against a uuid column fails with "column is of type uuid but expression is of
        // type text".
        var id = Guid.NewGuid();
        var (_, parameters) = Builder().BuildInsertQuery(new Dictionary<string, object>
        {
            ["customer"] = id.ToString()
        });

        Assert.Equal(id, Assert.IsType<Guid>(parameters["@customer"]));
    }

    [Fact]
    public void Currency_value_is_bound_as_a_decimal()
    {
        var (_, parameters) = Builder().BuildInsertQuery(new Dictionary<string, object>
        {
            ["total"] = 275.5d
        });

        Assert.Equal(275.5m, Assert.IsType<decimal>(parameters["@total"]));
    }

    [Fact]
    public void Empty_string_becomes_null_rather_than_failing_a_typed_column()
    {
        var (_, parameters) = Builder().BuildInsertQuery(new Dictionary<string, object>
        {
            ["customer"] = ""
        });

        Assert.Equal(DBNull.Value, parameters["@customer"]);
    }

    [Fact]
    public void Value_that_does_not_fit_its_column_is_rejected()
    {
        var ex = Assert.Throws<ExpressionCompilationException>(
            () => Builder().BuildInsertQuery(new Dictionary<string, object>
            {
                ["customer"] = "not-a-guid"
            }));

        Assert.Contains("not valid for field", ex.Message);
    }

    [Fact]
    public void Child_insert_carries_parent_id_and_ordinal()
    {
        var childEntity = new EntityDefinition
        {
            Id = Guid.NewGuid(), Name = "invoice_item", Label = "Invoice Item",
            TableName = "ent_invoice_item", IsChildTable = true
        };
        var childFields = new List<FieldDefinition>
        {
            new()
            {
                FieldName = "description", Label = "Description",
                FieldType = FieldType.Data, StorageMode = StorageMode.Column
            }
        };

        var parentId = Guid.NewGuid();
        var (sql, parameters) = new QueryBuilder(childEntity, childFields)
            .BuildInsertQuery(new Dictionary<string, object> { ["description"] = "Consulting" }, parentId, 2);

        Assert.Contains("parent_id", sql);
        Assert.Contains("idx", sql);
        Assert.Equal(parentId, parameters["parent_id"]);
        Assert.Equal(2, parameters["idx"]);
    }

    [Fact]
    public void A_parent_insert_carries_no_parent_columns()
    {
        var (sql, _) = Builder().BuildInsertQuery(new Dictionary<string, object>
        {
            ["reference"] = "INV-001"
        });

        Assert.DoesNotContain("parent_id", sql);
    }
}
