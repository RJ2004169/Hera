using System.Data.Common;
using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Infrastructure.Services;

/// <summary>
/// Reads and writes child-table rows — the line items of an invoice, and anything shaped
/// like them.
///
/// A Table field has no column on its parent. The rows live in the child entity's own
/// generated table, pointed back by <c>parent_id</c> and ordered by <c>idx</c>. The child
/// entity's name is carried in the Table field's Options, the same slot a Link field uses
/// for its target.
/// </summary>
public class ChildTableService
{
    private readonly HeraDbContext _context;

    public ChildTableService(HeraDbContext context)
    {
        _context = context;
    }

    public static bool IsChildTableField(FieldDefinition field)
        => field.FieldType == FieldType.Table && !string.IsNullOrWhiteSpace(field.Options);

    /// <summary>
    /// The child entity a Table field points at, with its fields loaded, or null when the
    /// field names an entity that does not exist.
    /// </summary>
    public async Task<EntityDefinition?> ResolveChildEntityAsync(FieldDefinition field)
    {
        if (!IsChildTableField(field)) return null;

        return await _context.EntityDefinitions
            .Include(e => e.Fields)
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Name == field.Options);
    }

    /// <summary>
    /// Loads every child row for one parent record, keyed by the Table field's name.
    ///
    /// Deliberately not done for list responses: one query per Table field per row is how a
    /// list view turns into hundreds of queries.
    /// </summary>
    public async Task<Dictionary<string, List<Dictionary<string, object?>>>> LoadChildrenAsync(
        IEnumerable<FieldDefinition> parentFields,
        Guid parentId)
    {
        var result = new Dictionary<string, List<Dictionary<string, object?>>>();

        foreach (var field in parentFields.Where(IsChildTableField))
        {
            var childEntity = await ResolveChildEntityAsync(field);
            if (childEntity == null) continue;

            result[field.FieldName] = await ReadRowsAsync(childEntity, parentId);
        }

        return result;
    }

    private async Task<List<Dictionary<string, object?>>> ReadRowsAsync(
        EntityDefinition childEntity,
        Guid parentId)
    {
        var builder = new QueryBuilder(childEntity, childEntity.Fields.ToList());
        builder.SelectFields(childEntity.Fields
            .Where(f => f.FieldType != FieldType.Table)
            .Select(f => f.FieldName)
            .ToList());

        var columns = builder.BuildChildSelectColumns();
        var sql = $"SELECT {columns} FROM \"{childEntity.TableName}\" " +
                  "WHERE \"parent_id\" = @parent_id ORDER BY \"idx\" ASC";

        var rows = new List<Dictionary<string, object?>>();

        await using var command = CreateCommand(sql);
        AddParameter(command, "parent_id", parentId);

        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>
    /// Replaces the full set of child rows for one parent, which is the write contract:
    /// the client sends the whole array and it becomes the truth.
    ///
    /// Diffing instead would need stable client-side row identity, and would still have to
    /// decide what an omitted row means. Replacing is unambiguous — but it does mean an
    /// omitted Table field must be left alone rather than treated as an empty array, or a
    /// partial update would quietly delete every line item. Callers pass only the fields
    /// actually present in the request.
    /// </summary>
    public async Task ReplaceChildrenAsync(
        EntityDefinition childEntity,
        Guid parentId,
        List<Dictionary<string, object>> rows)
    {
        await using (var delete = CreateCommand(
            $"DELETE FROM \"{childEntity.TableName}\" WHERE \"parent_id\" = @parent_id"))
        {
            AddParameter(delete, "parent_id", parentId);
            await delete.ExecuteNonQueryAsync();
        }

        var childFields = childEntity.Fields.ToList();

        for (var index = 0; index < rows.Count; index++)
        {
            // A fresh builder per row: each one accumulates its own bound parameters.
            var builder = new QueryBuilder(childEntity, childFields);
            var (sql, parameters) = builder.BuildInsertQuery(rows[index], parentId, index);

            await using var insert = CreateCommand(sql);
            foreach (var (name, value) in parameters)
            {
                AddParameter(insert, name, value);
            }
            await insert.ExecuteNonQueryAsync();
        }
    }

    /// <summary>
    /// Checks that every Link value points at a row that exists.
    ///
    /// Link fields are soft references — indexed but without a foreign-key constraint — so
    /// nothing in the database stops a dangling id. Validating here keeps entity creation
    /// order and deletes uncoupled, at the cost of one lookup per link on write.
    /// Returns the field names whose targets are missing.
    /// </summary>
    public async Task<List<string>> FindBrokenLinksAsync(
        IEnumerable<FieldDefinition> fields,
        IReadOnlyDictionary<string, object> values)
    {
        var broken = new List<string>();

        foreach (var field in fields.Where(f => f.FieldType == FieldType.Link))
        {
            if (!values.TryGetValue(field.FieldName, out var raw)) continue;
            if (raw is null or DBNull) continue;
            if (string.IsNullOrWhiteSpace(field.Options)) continue;

            if (!Guid.TryParse(raw.ToString(), out var targetId))
            {
                broken.Add(field.FieldName);
                continue;
            }

            var target = await _context.EntityDefinitions
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Name == field.Options);

            if (target == null || !await RowExistsAsync(target.TableName, targetId))
            {
                broken.Add(field.FieldName);
            }
        }

        return broken;
    }

    private async Task<bool> RowExistsAsync(string tableName, Guid id)
    {
        // tableName comes from EntityDefinition, never from a caller.
        await using var command = CreateCommand(
            $"SELECT 1 FROM \"{tableName}\" WHERE \"id\" = @id LIMIT 1");
        AddParameter(command, "id", id);

        return await command.ExecuteScalarAsync() != null;
    }

    private DbCommand CreateCommand(string sql)
    {
        var connection = _context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            connection.Open();
        }

        var command = connection.CreateCommand();
        command.CommandText = sql;

        // Enlist in the ambient transaction so parent and child writes commit together.
        var transaction = _context.Database.CurrentTransaction;
        if (transaction != null)
        {
            command.Transaction = transaction.GetDbTransaction();
        }

        return command;
    }

    private static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
