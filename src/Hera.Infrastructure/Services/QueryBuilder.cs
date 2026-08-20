using Hera.Core.Expressions;
using Hera.Core.Metadata;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Hera.Infrastructure.Services;

/// <summary>
/// Builds parameterised SQL for an entity's generated table: field selection,
/// WHERE filters compiled from the shared expression grammar, ORDER BY, and
/// keyset pagination.
///
/// Every caller-supplied identifier — in <c>fields=</c>, <c>filter=</c>, or <c>sort=</c> —
/// is resolved against the entity's declared fields before it reaches the SQL string.
/// Nothing from the request is interpolated unchecked.
/// </summary>
public class QueryBuilder
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 200;

    private readonly EntityDefinition _entity;
    private readonly List<FieldDefinition> _fields;
    private readonly Dictionary<string, FieldDefinition> _fieldLookup;
    private readonly List<string> _selectedFields = new();
    private readonly List<(string Field, bool Descending)> _sortFields = new();
    private readonly Dictionary<string, object> _parameters = new();

    private string? _whereFragment;
    private IReadOnlyList<string?>? _cursorValues;
    private int _limit = DefaultLimit;

    public QueryBuilder(EntityDefinition entity, List<FieldDefinition> fields)
    {
        _entity = entity;
        _fields = fields;
        _fieldLookup = fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Page size actually in effect, after clamping.</summary>
    public int EffectiveLimit => _limit;

    /// <summary>
    /// The sort keys used for both ORDER BY and the pagination cursor. An <c>id</c> key is
    /// always appended as a tiebreaker: without a total order, keyset pagination can skip
    /// or repeat rows whose sort values are equal.
    /// </summary>
    public IReadOnlyList<(string Field, bool Descending)> SortKeys
    {
        get
        {
            var keys = new List<(string, bool)>(_sortFields);
            if (!keys.Any(k => string.Equals(k.Item1, "id", StringComparison.OrdinalIgnoreCase)))
            {
                keys.Add(("id", false));
            }
            return keys;
        }
    }

    public QueryBuilder SelectFields(List<string>? fieldNames)
    {
        if (fieldNames == null || fieldNames.Count == 0)
        {
            _selectedFields.AddRange(_fields.Where(f => f.InListView).Select(f => f.FieldName));
        }
        else
        {
            foreach (var name in fieldNames)
            {
                // Validates the identifier and throws on anything unrecognised.
                ExpressionSqlCompiler.ResolveColumn(name, _fieldLookup);
                _selectedFields.Add(name);
            }
        }
        return this;
    }

    public QueryBuilder Filter(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return this;
        }

        Expression ast;
        try
        {
            ast = new ExpressionParser(expression).Parse();
        }
        catch (Exception ex) when (ex is not ExpressionCompilationException)
        {
            throw new ExpressionCompilationException($"Invalid filter expression: {ex.Message}");
        }

        var compiler = new ExpressionSqlCompiler(_fields, _parameters);
        _whereFragment = compiler.Compile(ast);
        return this;
    }

    public QueryBuilder Sort(List<(string Field, bool Descending)>? sortFields)
    {
        if (sortFields == null)
        {
            return this;
        }

        foreach (var sort in sortFields)
        {
            ExpressionSqlCompiler.ResolveColumn(sort.Field, _fieldLookup);
            _sortFields.Add(sort);
        }
        return this;
    }

    public QueryBuilder Limit(int limit)
    {
        _limit = Math.Clamp(limit, 1, MaxLimit);
        return this;
    }

    public QueryBuilder WithCursor(string? cursor)
    {
        _cursorValues = Cursor.TryDecode(cursor);
        return this;
    }

    /// <summary>
    /// Builds the pagination token for the row that ended the current page.
    /// </summary>
    public string BuildCursorFor(IReadOnlyDictionary<string, object> record)
    {
        var values = SortKeys
            .Select(key => FormatCursorValue(record.TryGetValue(key.Field, out var v) ? v : null))
            .ToList();
        return Cursor.Encode(values);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildSelectQuery()
    {
        var sql = new StringBuilder();
        sql.Append($"SELECT {BuildColumnList()} FROM \"{_entity.TableName}\"");

        var clauses = new List<string>();
        if (_whereFragment != null)
        {
            clauses.Add(_whereFragment);
        }

        var keyset = BuildKeysetPredicate();
        if (keyset != null)
        {
            clauses.Add(keyset);
        }

        if (clauses.Count > 0)
        {
            sql.Append(" WHERE ").Append(string.Join(" AND ", clauses));
        }

        sql.Append(" ORDER BY ");
        sql.Append(string.Join(", ", SortKeys.Select(key =>
            $"{ExpressionSqlCompiler.ResolveColumn(key.Field, _fieldLookup)} {(key.Descending ? "DESC" : "ASC")}")));

        // One extra row tells the caller whether another page exists, without a COUNT.
        sql.Append($" LIMIT {_limit + 1}");

        return (sql.ToString(), _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildSelectByIdQuery(Guid id)
    {
        var sql = $"SELECT {BuildColumnList()} FROM \"{_entity.TableName}\" WHERE \"id\" = @id";
        _parameters["id"] = id;
        return (sql, _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildInsertQuery(Dictionary<string, object> values)
    {
        var sql = new StringBuilder();
        var columns = new List<string> { "id", "created_at", "modified_at" };
        var paramNames = new List<string> { "@id", "@created_at", "@modified_at" };

        _parameters["id"] = Guid.NewGuid();
        _parameters["created_at"] = DateTime.UtcNow;
        _parameters["modified_at"] = DateTime.UtcNow;

        // JsonbKey fields live inside custom_data, not as columns of their own.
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

        sql.Append($"INSERT INTO \"{_entity.TableName}\" (");
        sql.Append(string.Join(", ", columns));
        sql.Append(") VALUES (");
        sql.Append(string.Join(", ", paramNames));
        sql.Append(") RETURNING \"id\"");

        return (sql.ToString(), _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildUpdateQuery(Guid id, Dictionary<string, object> values)
    {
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
            // Merge rather than replace, so keys absent from this request survive.
            setClauses.Add("\"custom_data\" = COALESCE(\"custom_data\", '{}'::jsonb) || @custom_data::jsonb");
            _parameters["custom_data"] = JsonSerializer.Serialize(jsonbValues);
        }

        setClauses.Add("\"modified_at\" = @modified_at");
        _parameters["modified_at"] = DateTime.UtcNow;
        _parameters["id"] = id;

        var sql = $"UPDATE \"{_entity.TableName}\" SET {string.Join(", ", setClauses)} WHERE \"id\" = @id";
        return (sql, _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildDeleteQuery(Guid id)
    {
        var sql = $"DELETE FROM \"{_entity.TableName}\" WHERE \"id\" = @id";
        _parameters["id"] = id;
        return (sql, _parameters);
    }

    /// <summary>
    /// Standard keyset seek. For sort keys k1..kn this produces
    /// <c>(k1 &gt; v1) OR (k1 = v1 AND ((k2 &gt; v2) OR ...))</c>, with the comparison
    /// flipped per key so mixed ascending/descending sorts stay correct.
    /// </summary>
    private string? BuildKeysetPredicate()
    {
        var keys = SortKeys;
        if (_cursorValues == null || _cursorValues.Count != keys.Count)
        {
            // No cursor, or one that no longer matches the sort — start from the beginning.
            return null;
        }
        return BuildKeysetPredicate(keys, 0);
    }

    private string BuildKeysetPredicate(IReadOnlyList<(string Field, bool Descending)> keys, int index)
    {
        var (fieldName, descending) = keys[index];
        var column = ExpressionSqlCompiler.ResolveColumn(fieldName, _fieldLookup);
        var paramName = $"@cur{index}";
        _parameters[$"cur{index}"] = CoerceCursorValue(fieldName, _cursorValues![index]);

        var seek = $"{column} {(descending ? "<" : ">")} {paramName}";
        if (index == keys.Count - 1)
        {
            return $"({seek})";
        }

        return $"(({seek}) OR ({column} = {paramName} AND {BuildKeysetPredicate(keys, index + 1)}))";
    }

    private static string? FormatCursorValue(object? value) => value switch
    {
        null => null,
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    /// <summary>
    /// Cursor values travel as text, so they are converted back to the CLR type the
    /// column expects before being bound.
    /// </summary>
    private object CoerceCursorValue(string fieldName, string? raw)
    {
        if (raw == null)
        {
            return DBNull.Value;
        }

        if (string.Equals(fieldName, "id", StringComparison.OrdinalIgnoreCase))
        {
            return Guid.TryParse(raw, out var guid) ? guid : DBNull.Value;
        }

        if (ExpressionSqlCompiler.IsSystemColumn(fieldName))
        {
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var ts)
                ? ts
                : raw;
        }

        if (!_fieldLookup.TryGetValue(fieldName, out var field))
        {
            return raw;
        }

        try
        {
            return field.FieldType switch
            {
                FieldType.Int => long.Parse(raw, CultureInfo.InvariantCulture),
                FieldType.Float or FieldType.Currency => decimal.Parse(raw, CultureInfo.InvariantCulture),
                FieldType.Date or FieldType.DateTime =>
                    DateTime.Parse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                FieldType.Check => bool.Parse(raw),
                _ => raw
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return raw;
        }
    }

    /// <summary>
    /// Builds the SELECT list. Sort keys are always included even if the caller did not
    /// ask for them, because the next page's cursor is derived from the last row's
    /// sort values.
    /// </summary>
    private string BuildColumnList()
    {
        var wanted = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string name)
        {
            if (seen.Add(name)) wanted.Add(name);
        }

        Add("id");
        foreach (var field in _selectedFields) Add(field);
        foreach (var key in SortKeys) Add(key.Field);

        var columns = new List<string>();
        foreach (var name in wanted)
        {
            var reference = ExpressionSqlCompiler.ResolveColumn(name, _fieldLookup);
            // A JSONB extraction needs an alias so it comes back under the field's own name.
            columns.Add(reference.StartsWith("(\"custom_data\"") ? $"{reference} AS \"{name}\"" : reference);
        }

        return string.Join(", ", columns);
    }
}
