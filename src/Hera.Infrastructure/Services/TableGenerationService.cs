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
        var sql = new StringBuilder();
        sql.AppendLine($"CREATE TABLE IF NOT EXISTS \"{entity.TableName}\" (");

        // System columns
        sql.AppendLine("  \"id\" uuid PRIMARY KEY DEFAULT gen_random_uuid(),");
        sql.AppendLine("  \"created_at\" timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP,");
        sql.AppendLine("  \"modified_at\" timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP,");

        if (entity.IsSubmittable)
        {
            sql.AppendLine("  \"workflow_state\" varchar(50) DEFAULT 'Draft',");
        }

        if (entity.IsTree)
        {
            sql.AppendLine("  \"parent_id\" uuid,");
            sql.AppendLine("  \"idx\" integer,");
        }

        // Field columns
        var columnFields = fields.Where(f => f.StorageMode == StorageMode.Column).ToList();
        foreach (var field in columnFields)
        {
            var columnDef = GenerateColumnSQL(field);
            sql.Append($"  \"{field.FieldName}\" {columnDef}");

            if (field != columnFields.Last() || fields.Any(f => f.StorageMode == StorageMode.JsonbKey))
            {
                sql.AppendLine(",");
            }
            else
            {
                sql.AppendLine();
            }
        }

        // JSONB for custom fields
        if (fields.Any(f => f.StorageMode == StorageMode.JsonbKey))
        {
            sql.AppendLine("  \"custom_data\" jsonb DEFAULT '{}'::jsonb");
        }

        sql.AppendLine(");");

        // Create indexes if needed
        if (fields.Any(f => f.InStandardFilter && f.StorageMode == StorageMode.JsonbKey))
        {
            sql.AppendLine($"CREATE INDEX IF NOT EXISTS \"idx_{entity.TableName}_custom_data\" ON \"{entity.TableName}\" USING GIN (custom_data);");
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
            _ => "text"
        };

        var nullable = field.IsRequired ? "NOT NULL" : "NULL";
        var unique = field.IsUnique ? "UNIQUE" : "";
        var defaultVal = field.DefaultValue != null ? $"DEFAULT '{field.DefaultValue}'" : "";

        return $"{columnType} {nullable} {unique} {defaultVal}".Trim();
    }
}
