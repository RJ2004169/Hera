using Microsoft.EntityFrameworkCore;
using Hera.Core.Metadata;
using System.Text;

namespace Hera.Infrastructure.Services;

public class TableGenerationService
{
    private readonly HeraDbContext _context;

    public TableGenerationService(HeraDbContext context)
    {
        _context = context;
    }

    public async Task<bool> CreateTableAsync(EntityDefinition entity)
    {
        try
        {
            var fields = await _context.FieldDefinitions
                .Where(f => f.EntityDefinitionId == entity.Id)
                .OrderBy(f => f.SortOrder)
                .ToListAsync();

            var sql = GenerateCreateTableSQL(entity, fields);

            // Note: this is the DbContext's own connection, not a new one. Disposing it
            // here would break every later query in the same scope.
            var connection = _context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync();
            }

            using (var command = connection.CreateCommand())
            {
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync();
            }

            return true;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to create table {entity.TableName}: {ex.Message}", ex);
        }
    }

    private string GenerateCreateTableSQL(EntityDefinition entity, List<FieldDefinition> fields)
    {
        var columns = new List<string>
        {
            "\"id\" uuid PRIMARY KEY DEFAULT gen_random_uuid()",
            "\"created_at\" timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP",
            "\"modified_at\" timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP"
        };

        if (entity.IsSubmittable)
        {
            columns.Add("\"workflow_state\" varchar(50) DEFAULT 'Draft'");

            // Amending a cancelled document creates a replacement rather than reopening it,
            // so the new record points back at what it supersedes.
            columns.Add("\"amended_from\" uuid");
        }

        // Both shapes need a parent pointer and an ordinal, but they mean different things:
        // for a tree, parent_id points at another row in this same table; for a child table,
        // it points at a row in the owning entity's table.
        if (entity.IsTree || entity.IsChildTable)
        {
            columns.Add("\"parent_id\" uuid");
            columns.Add("\"idx\" integer NOT NULL DEFAULT 0");
        }

        // A Table field has no column here at all — its data lives in the child entity's
        // own table, keyed by parent_id. Emitting a column for it would silently create a
        // text column that nothing ever writes to.
        var columnFields = fields
            .Where(f => f.StorageMode == StorageMode.Column && f.FieldType != FieldType.Table)
            .ToList();

        columns.AddRange(columnFields.Select(f => $"\"{f.FieldName}\" {GenerateColumnSQL(f)}"));

        // Unconditional, not "only if a JSONB field exists today". Fields added later are
        // JSONB-backed by design, and an entity is routinely created before it has any
        // fields at all — so a table without this column would break the moment someone
        // added one, with a column-does-not-exist error at write time.
        columns.Add("\"custom_data\" jsonb NOT NULL DEFAULT '{}'::jsonb");

        var sql = new StringBuilder();
        sql.AppendLine($"CREATE TABLE IF NOT EXISTS \"{entity.TableName}\" (");
        sql.AppendLine("  " + string.Join(",\n  ", columns));
        sql.AppendLine(");");

        // Always indexed, for the same reason the column is always present: which JSONB
        // fields will be filtered on is not known when the table is built. The write cost of
        // a GIN index is the price of not having to alter the table later.
        sql.AppendLine(
            $"CREATE INDEX IF NOT EXISTS \"idx_{entity.TableName}_custom_data\" " +
            $"ON \"{entity.TableName}\" USING GIN (custom_data);");

        // Child rows are always fetched by parent, so this index is not optional.
        if (entity.IsTree || entity.IsChildTable)
        {
            sql.AppendLine(
                $"CREATE INDEX IF NOT EXISTS \"idx_{entity.TableName}_parent\" " +
                $"ON \"{entity.TableName}\" (\"parent_id\", \"idx\");");
        }

        // Link values are soft references validated in code rather than real foreign keys,
        // so they get an index for lookup but no constraint. See ARCHITECTURE_NOTES.md.
        foreach (var link in columnFields.Where(f => f.FieldType == FieldType.Link))
        {
            sql.AppendLine(
                $"CREATE INDEX IF NOT EXISTS \"idx_{entity.TableName}_{link.FieldName}\" " +
                $"ON \"{entity.TableName}\" (\"{link.FieldName}\");");
        }

        return sql.ToString();
    }

    private string GenerateColumnSQL(FieldDefinition field)
    {
        var columnType = field.FieldType switch
        {
            FieldType.Data => "text",
            FieldType.Text => "text",
            FieldType.Int => "integer",
            FieldType.Float => "numeric",
            FieldType.Currency => $"numeric(19, {field.Precision ?? 2})",
            FieldType.Date => "date",
            FieldType.DateTime => "timestamp",
            FieldType.Select => "varchar(255)",
            FieldType.Link => "uuid",
            FieldType.Check => "boolean",
            FieldType.Attach => "varchar(500)",
            FieldType.Json => "jsonb",
            FieldType.Code => "text",

            // Explicit rather than a default arm: a Table field reaching here means the
            // caller forgot to filter it out, and silently making it text is how you get a
            // column that looks fine and holds nothing.
            FieldType.Table => throw new InvalidOperationException(
                $"Field '{field.FieldName}' is a Table field and has no column of its own."),

            _ => throw new InvalidOperationException(
                $"No column type mapping for field type {field.FieldType}.")
        };

        var nullable = field.IsRequired ? "NOT NULL" : "NULL";
        var unique = field.IsUnique ? "UNIQUE" : "";
        var defaultVal = field.DefaultValue != null ? $"DEFAULT '{field.DefaultValue}'" : "";

        return $"{columnType} {nullable} {unique} {defaultVal}".Trim();
    }
}
