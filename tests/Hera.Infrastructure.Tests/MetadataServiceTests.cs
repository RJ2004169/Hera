using Hera.Core.Metadata;
using Hera.Infrastructure.Services;

namespace Hera.Infrastructure.Tests;

/// <summary>
/// Name validation is the security-relevant part here: an entity name becomes a table name
/// and a field name becomes a column name, and unlike a query value there is no bound-
/// parameter equivalent for an identifier. Everything reaching DDL has to be checked, not
/// escaped.
/// </summary>
public class MetadataNameValidationTests
{
    [Theory]
    [InlineData("supplier")]
    [InlineData("sales_order")]
    [InlineData("item2")]
    [InlineData("a")]
    public void Accepts_plain_lowercase_identifiers(string name)
    {
        Assert.Null(MetadataService.ValidateName(name, "Entity name"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void Rejects_empty(string? name)
    {
        Assert.NotNull(MetadataService.ValidateName(name, "Entity name"));
    }

    [Theory]
    [InlineData("Supplier")]        // uppercase would need quoting forever after
    [InlineData("2fast")]           // cannot start with a digit
    [InlineData("_leading")]        // reserved-looking
    [InlineData("has space")]
    [InlineData("has-dash")]
    [InlineData("has.dot")]
    public void Rejects_anything_that_is_not_a_boring_identifier(string name)
    {
        Assert.NotNull(MetadataService.ValidateName(name, "Entity name"));
    }

    [Theory]
    [InlineData("drop table users; --")]
    [InlineData("a\"; DROP TABLE ent_contact; --")]
    [InlineData("a'); DELETE FROM ent_contact; --")]
    public void Rejects_names_carrying_sql(string name)
    {
        // These would otherwise be interpolated into CREATE TABLE.
        Assert.NotNull(MetadataService.ValidateName(name, "Entity name"));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("created_at")]
    [InlineData("modified_at")]
    [InlineData("custom_data")]
    [InlineData("workflow_state")]
    [InlineData("parent_id")]
    [InlineData("idx")]
    [InlineData("amended_from")]
    public void Rejects_names_that_collide_with_system_columns(string name)
    {
        var error = MetadataService.ValidateName(name, "Field name");

        Assert.NotNull(error);
        Assert.Contains("reserved", error);
    }

    [Fact]
    public void Reserved_check_ignores_case()
    {
        // The name would be rejected for its capitals anyway; this pins that the reserved
        // list is not case-sensitive, so a future relaxation of the pattern stays safe.
        Assert.NotNull(MetadataService.ValidateName("ID", "Field name"));
    }

    [Fact]
    public void Rejects_a_name_too_long_for_a_postgres_identifier()
    {
        Assert.NotNull(MetadataService.ValidateName(new string('a', 64), "Entity name"));
    }

    [Fact]
    public void The_message_names_what_was_being_validated()
    {
        var error = MetadataService.ValidateName("Bad Name", "Field name");

        Assert.NotNull(error);
        Assert.StartsWith("Field name", error);
    }
}

/// <summary>
/// Pins the storage decision, since it is the reason adding a field needs no DDL.
/// </summary>
public class FieldStorageModeTests
{
    [Fact]
    public void The_generated_table_always_carries_custom_data()
    {
        // An entity is routinely created before it has any fields, and every field added
        // afterwards is JSONB-backed. A table without this column would fail at the first
        // write with "column custom_data does not exist" — which is exactly what happened
        // before it was made unconditional.
        var entity = new EntityDefinition
        {
            Id = Guid.NewGuid(), Name = "supplier", Label = "Supplier",
            TableName = "ent_supplier", ModuleId = Guid.NewGuid()
        };

        var sql = TableGenerationTestAccess.Generate(entity, new List<FieldDefinition>());

        Assert.Contains("custom_data", sql);
        Assert.Contains("GIN (custom_data)", sql);
    }

    [Fact]
    public void A_table_field_never_becomes_a_column()
    {
        var entity = new EntityDefinition
        {
            Id = Guid.NewGuid(), Name = "invoice", Label = "Invoice",
            TableName = "ent_invoice", ModuleId = Guid.NewGuid()
        };
        var fields = new List<FieldDefinition>
        {
            new()
            {
                FieldName = "items", Label = "Items", FieldType = FieldType.Table,
                StorageMode = StorageMode.Column, Options = "invoice_item"
            }
        };

        var sql = TableGenerationTestAccess.Generate(entity, fields);

        Assert.DoesNotContain("\"items\"", sql);
    }

    [Fact]
    public void A_submittable_entity_gets_its_lifecycle_columns()
    {
        var entity = new EntityDefinition
        {
            Id = Guid.NewGuid(), Name = "invoice", Label = "Invoice",
            TableName = "ent_invoice", IsSubmittable = true, ModuleId = Guid.NewGuid()
        };

        var sql = TableGenerationTestAccess.Generate(entity, new List<FieldDefinition>());

        Assert.Contains("workflow_state", sql);
        Assert.Contains("amended_from", sql);
    }

    [Fact]
    public void A_child_table_gets_a_parent_pointer_and_an_index_on_it()
    {
        var entity = new EntityDefinition
        {
            Id = Guid.NewGuid(), Name = "invoice_item", Label = "Invoice Item",
            TableName = "ent_invoice_item", IsChildTable = true, ModuleId = Guid.NewGuid()
        };

        var sql = TableGenerationTestAccess.Generate(entity, new List<FieldDefinition>());

        Assert.Contains("parent_id", sql);
        Assert.Contains("idx", sql);
        Assert.Contains("(\"parent_id\", \"idx\")", sql);
    }
}

/// <summary>
/// Reaches the DDL builder without a database. The generator is deterministic and takes only
/// metadata, so its output can be asserted directly.
/// </summary>
internal static class TableGenerationTestAccess
{
    public static string Generate(EntityDefinition entity, List<FieldDefinition> fields)
    {
        var method = typeof(TableGenerationService).GetMethod(
            "GenerateCreateTableSQL",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        Assert.NotNull(method);

        var service = (TableGenerationService)System.Runtime.CompilerServices
            .RuntimeHelpers.GetUninitializedObject(typeof(TableGenerationService));

        return (string)method!.Invoke(service, new object[] { entity, fields })!;
    }
}
