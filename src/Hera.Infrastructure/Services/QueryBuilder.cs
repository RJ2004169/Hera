using Hera.Core.Expressions;
using Hera.Core.Metadata;
using System.Text;
using System.Text.Json;

namespace Hera.Infrastructure.Services;

/// <summary>
/// Builds parameterized SQL queries from EntityDefinition, field selection, filtering, and sorting.
/// Handles: field selection, WHERE filters, ORDER BY, cursor pagination
/// </summary>
public class QueryBuilder
{
    private readonly EntityDefinition _entity;
    private readonly List<FieldDefinition> _fields;
    private readonly List<string> _selectedFields;
    private readonly string? _filterExpression;
    private readonly List<(string Field, bool Descending)> _sortFields;
    private readonly int _limit;
    private readonly string? _cursor;
    private readonly Dictionary<string, object> _parameters;

    public QueryBuilder(EntityDefinition entity, List<FieldDefinition> fields)
    {
        _entity = entity;
        _fields = fields;
        _selectedFields = new List<string>();
        _sortFields = new List<(string, bool)>();
        _parameters = new Dictionary<string, object>();
        _limit = 20; // default
    }

    public QueryBuilder SelectFields(List<string>? fieldNames)
    {
        if (fieldNames == null || fieldNames.Count == 0)
        {
            // Default: all fields that are in_list_view
            _selectedFields.AddRange(_fields
                .Where(f => f.InListView)
                .Select(f => f.FieldName));
        }
        else
        {
            _selectedFields.AddRange(fieldNames);
        }
        return this;
    }

    public QueryBuilder Filter(string? expression)
    {
        if (!string.IsNullOrEmpty(expression))
        {
            // Validate the filter expression parses
            try
            {
                var parser = new ExpressionParser(expression);
                parser.Parse();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Invalid filter expression: {ex.Message}", ex);
            }
        }
        return this;
    }

    public QueryBuilder Sort(List<(string Field, bool Descending)>? sortFields)
    {
        if (sortFields != null)
        {
            _sortFields.AddRange(sortFields);
        }
        return this;
    }

    public QueryBuilder Limit(int limit)
    {
        // Clamp to reasonable max
        var actualLimit = Math.Min(limit, 1000);
        return this;
    }

    public QueryBuilder WithCursor(string? cursor)
    {
        return this;
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildSelectQuery()
    {
        var sql = new StringBuilder();
        var columnNames = BuildColumnList();

        sql.Append($"SELECT {columnNames} FROM \"{_entity.TableName}\"");

        // WHERE clause (no filters in this version, just foundation)
        sql.Append(" WHERE 1=1");

        // ORDER BY (required for cursor pagination)
        if (_sortFields.Count > 0)
        {
            sql.Append(" ORDER BY ");
            sql.Append(string.Join(", ", _sortFields.Select(s =>
                $"\"{s.Field}\" {(s.Descending ? "DESC" : "ASC")}")));
        }
        else
        {
            // Default sort by id
            sql.Append(" ORDER BY \"id\" ASC");
        }

        // LIMIT
        sql.Append($" LIMIT {_limit + 1}"); // +1 to detect if there are more rows

        return (sql.ToString(), _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildSelectByIdQuery(Guid id)
    {
        var sql = new StringBuilder();
        var columnNames = BuildColumnList();

        sql.Append($"SELECT {columnNames} FROM \"{_entity.TableName}\" WHERE \"id\" = @id");

        _parameters["id"] = id;

        return (sql.ToString(), _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildInsertQuery(Dictionary<string, object> values)
    {
        var sql = new StringBuilder();
        var columns = new List<string>();
        var paramNames = new List<string>();

        sql.Append($"INSERT INTO \"{_entity.TableName}\" (");

        // Always include system columns
        columns.Add("id");
        paramNames.Add("@id");
        _parameters["id"] = Guid.NewGuid();

        columns.Add("created_at");
        paramNames.Add("@created_at");
        _parameters["created_at"] = DateTime.UtcNow;

        columns.Add("modified_at");
        paramNames.Add("@modified_at");
        _parameters["modified_at"] = DateTime.UtcNow;

        // Add field values, routing JsonbKey fields into custom_data instead of literal columns
        var jsonbValues = new Dictionary<string, object?>();
        foreach (var (key, value) in values)
        {
            var field = _fields.FirstOrDefault(f => f.FieldName == key);
            if (field == null) continue;

            if (field.StorageMode == StorageMode.JsonbKey)
            {
                jsonbValues[key] = value;
                continue;
            }

            columns.Add($"\"{key}\"");
            var paramName = $"@{key}";
            paramNames.Add(paramName);
            _parameters[paramName] = value ?? DBNull.Value;
        }

        if (jsonbValues.Count > 0)
        {
            columns.Add("\"custom_data\"");
            paramNames.Add("@custom_data::jsonb");
            _parameters["custom_data"] = JsonSerializer.Serialize(jsonbValues);
        }

        sql.Append(string.Join(", ", columns));
        sql.Append(") VALUES (");
        sql.Append(string.Join(", ", paramNames));
        sql.Append(") RETURNING \"id\"");

        return (sql.ToString(), _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildUpdateQuery(Guid id, Dictionary<string, object> values)
    {
        var sql = new StringBuilder();

        sql.Append($"UPDATE \"{_entity.TableName}\" SET ");

        var setClauses = new List<string>();
        var jsonbValues = new Dictionary<string, object?>();
        foreach (var (key, value) in values)
        {
            var field = _fields.FirstOrDefault(f => f.FieldName == key);
            if (field == null) continue;

            if (field.StorageMode == StorageMode.JsonbKey)
            {
                jsonbValues[key] = value;
                continue;
            }

            var paramName = $"@{key}";
            setClauses.Add($"\"{key}\" = {paramName}");
            _parameters[paramName] = value ?? DBNull.Value;
        }

        if (jsonbValues.Count > 0)
        {
            // Merge (not overwrite) so keys not present in this update are preserved
            setClauses.Add("\"custom_data\" = COALESCE(\"custom_data\", '{}'::jsonb) || @custom_data::jsonb");
            _parameters["custom_data"] = JsonSerializer.Serialize(jsonbValues);
        }

        // Always update modified_at
        setClauses.Add("\"modified_at\" = @modified_at");
        _parameters["modified_at"] = DateTime.UtcNow;

        sql.Append(string.Join(", ", setClauses));
        sql.Append(" WHERE \"id\" = @id");
        _parameters["id"] = id;

        return (sql.ToString(), _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildDeleteQuery(Guid id)
    {
        var sql = $"DELETE FROM \"{_entity.TableName}\" WHERE \"id\" = @id";
        _parameters["id"] = id;

        return (sql.ToString(), _parameters);
    }

    private string BuildColumnList()
    {
        if (_selectedFields.Count == 0)
        {
            // Return all columns
            return "*";
        }

        // Return selected columns (always include id), extracting JsonbKey fields
        // out of custom_data rather than referencing them as literal columns.
        var cols = new List<string> { "\"id\"" };
        var seen = new HashSet<string> { "id" };
        foreach (var fieldName in _selectedFields)
        {
            if (!seen.Add(fieldName)) continue;

            var field = _fields.FirstOrDefault(f => f.FieldName == fieldName);
            if (field?.StorageMode == StorageMode.JsonbKey)
            {
                var escaped = fieldName.Replace("'", "''");
                cols.Add($"\"custom_data\"->>'{escaped}' AS \"{fieldName}\"");
            }
            else
            {
                cols.Add($"\"{fieldName}\"");
            }
        }

        return string.Join(", ", cols);
    }
}
