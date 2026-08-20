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
    private string? _permissionFragment;
    private DateTime? _expectedModifiedAt;
    private IReadOnlySet<string>? _readableFields;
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
    /// The bound parameters for the statement being built. Exposed so a permission
    /// predicate compiled outside this class can bind its values into the same command.
    /// </summary>
    public Dictionary<string, object> Parameters => _parameters;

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

    /// <summary>
    /// Narrows every subsequent operation to the fields a caller may read. Null means no
    /// field-level restriction applies. Must be set before SelectFields, Filter, or Sort.
    /// </summary>
    public QueryBuilder RestrictToFields(IReadOnlySet<string>? readable)
    {
        _readableFields = readable;
        return this;
    }

    private bool IsReadable(string fieldName)
        => _readableFields == null
           || ExpressionSqlCompiler.IsSystemColumn(fieldName)
           || _readableFields.Contains(fieldName);

    /// <summary>
    /// Rejects a hidden field using the same message as a field that does not exist.
    /// Distinguishing the two would confirm the field is there, which is itself a leak.
    /// </summary>
    private void RequireReadable(string fieldName)
    {
        if (!IsReadable(fieldName))
        {
            throw new ExpressionCompilationException($"Unknown field '{fieldName}'.");
        }

        if (_fieldLookup.TryGetValue(fieldName, out var field) && field.FieldType == FieldType.Table)
        {
            throw new ExpressionCompilationException(
                $"'{fieldName}' is a child table and cannot be filtered or sorted on.");
        }
    }

    public QueryBuilder SelectFields(List<string>? fieldNames)
    {
        if (fieldNames == null || fieldNames.Count == 0)
        {
            _selectedFields.AddRange(_fields
                .Where(f => f.InListView && f.FieldType != FieldType.Table && IsReadable(f.FieldName))
                .Select(f => f.FieldName));
        }
        else
        {
            foreach (var name in fieldNames)
            {
                // Validates the identifier and throws on anything unrecognised.
                ExpressionSqlCompiler.ResolveColumn(name, _fieldLookup);

                // An explicitly requested but unreadable field is dropped rather than
                // refused, so a caller asking for a wide field list still gets a response.
                if (IsReadable(name))
                {
                    _selectedFields.Add(name);
                }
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

        // Filtering on a field the caller cannot read would leak its values a row at a time.
        foreach (var referenced in ExpressionSqlCompiler.ReferencedFields(ast))
        {
            RequireReadable(referenced);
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
            // Ordering by a hidden field leaks its relative values.
            RequireReadable(sort.Field);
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
    /// Restricts every statement this builder produces to the rows a user may touch.
    /// Applied as a WHERE predicate so the database does the filtering — rows the caller
    /// cannot see are never fetched, and an update or delete cannot reach past it.
    /// </summary>
    public QueryBuilder PermissionPredicate(string? sql)
    {
        _permissionFragment = sql;
        return this;
    }

    /// <summary>
    /// Restricts an update to the exact version of the record the caller read.
    ///
    /// Without it, two people editing the same record both succeed and the later write
    /// silently discards the earlier one — with no error, and nothing in the response to
    /// suggest anything was lost. Adding the timestamp to the WHERE turns that into a
    /// conflict the caller can be told about.
    /// </summary>
    public QueryBuilder ExpectUnchangedSince(DateTime? modifiedAt)
    {
        _expectedModifiedAt = modifiedAt;
        return this;
    }

    private string WhereClause(params string?[] extraClauses)
    {
        var clauses = new List<string>();
        if (_permissionFragment != null) clauses.Add(_permissionFragment);
        if (_whereFragment != null) clauses.Add(_whereFragment);
        clauses.AddRange(extraClauses.Where(c => c != null)!);

        return clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses);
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

        sql.Append(WhereClause(BuildKeysetPredicate()));

        sql.Append(" ORDER BY ");
        sql.Append(string.Join(", ", SortKeys.Select(key =>
            $"{ExpressionSqlCompiler.ResolveColumn(key.Field, _fieldLookup)} {(key.Descending ? "DESC" : "ASC")}")));

        // One extra row tells the caller whether another page exists, without a COUNT.
        sql.Append($" LIMIT {_limit + 1}");

        return (sql.ToString(), _parameters);
    }

    /// <summary>
    /// The SELECT list alone, for callers that supply their own FROM and WHERE — child-row
    /// reads, which are keyed by parent rather than by id.
    /// </summary>
    public string BuildChildSelectColumns() => BuildColumnList();

    public (string Sql, Dictionary<string, object> Parameters) BuildSelectByIdQuery(Guid id)
    {
        _parameters["id"] = id;
        var sql = $"SELECT {BuildColumnList()} FROM \"{_entity.TableName}\"{WhereClause("\"id\" = @id")}";
        return (sql, _parameters);
    }

    /// <summary>
    /// Builds an INSERT. <paramref name="parentId"/> and <paramref name="idx"/> are supplied
    /// when inserting a child-table row, which is owned by a parent record and ordered
    /// within it.
    /// </summary>
    public (string Sql, Dictionary<string, object> Parameters) BuildInsertQuery(
        Dictionary<string, object> values,
        Guid? parentId = null,
        int? idx = null)
    {
        var sql = new StringBuilder();
        var columns = new List<string> { "id", "created_at", "modified_at" };
        var paramNames = new List<string> { "@id", "@created_at", "@modified_at" };

        _parameters["id"] = Guid.NewGuid();
        _parameters["created_at"] = DateTime.UtcNow;
        _parameters["modified_at"] = DateTime.UtcNow;

        if (parentId.HasValue)
        {
            columns.Add("\"parent_id\"");
            paramNames.Add("@parent_id");
            _parameters["parent_id"] = parentId.Value;

            columns.Add("\"idx\"");
            paramNames.Add("@idx");
            _parameters["idx"] = idx ?? 0;
        }

        // JsonbKey fields live inside custom_data, not as columns of their own.
        var jsonbValues = new Dictionary<string, object?>();
        foreach (var (key, value) in values)
        {
            var field = _fields.FirstOrDefault(f => f.FieldName == key);
            if (field == null || field.FieldType == FieldType.Table) continue;

            if (field.StorageMode == StorageMode.JsonbKey)
            {
                jsonbValues[key] = value;
                continue;
            }

            columns.Add($"\"{key}\"");
            var paramName = $"@{key}";
            paramNames.Add(paramName);
            _parameters[paramName] = CoerceForColumn(field, value);
        }

        if (_entity.IsTree && values.TryGetValue("parent_id", out var newParent))
        {
            columns.Add("\"parent_id\"");
            paramNames.Add("@parent_id");
            _parameters["parent_id"] = CoerceParentId(newParent);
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
            if (field == null || field.FieldType == FieldType.Table) continue;

            if (field.StorageMode == StorageMode.JsonbKey)
            {
                jsonbValues[key] = value;
                continue;
            }

            var paramName = $"@{key}";
            setClauses.Add($"\"{key}\" = {paramName}");
            _parameters[paramName] = CoerceForColumn(field, value);
        }

        if (_entity.IsTree && values.TryGetValue("parent_id", out var movedParent))
        {
            setClauses.Add("\"parent_id\" = @parent_id");
            _parameters["parent_id"] = CoerceParentId(movedParent);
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

        string? concurrency = null;
        if (_expectedModifiedAt.HasValue)
        {
            // Compared to the microsecond, matching the precision Postgres stores.
            concurrency = "\"modified_at\" = @expected_modified_at";
            _parameters["expected_modified_at"] = _expectedModifiedAt.Value;
        }

        var sql = $"UPDATE \"{_entity.TableName}\" SET {string.Join(", ", setClauses)}" +
                  WhereClause("\"id\" = @id", concurrency);
        return (sql, _parameters);
    }

    public (string Sql, Dictionary<string, object> Parameters) BuildDeleteQuery(Guid id)
    {
        _parameters["id"] = id;
        var sql = $"DELETE FROM \"{_entity.TableName}\"{WhereClause("\"id\" = @id")}";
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

    /// <summary>
    /// Converts an incoming value to the CLR type its column expects.
    ///
    /// JSON gives us strings and numbers; Postgres columns are uuid, date, numeric, and so
    /// on. Npgsql binds by CLR type, so a Link arriving as a string is offered to a uuid
    /// column as text and the insert fails. Only Column-mode fields need this — JSONB keeps
    /// values in their JSON-native shape.
    /// </summary>
    private static object CoerceForColumn(FieldDefinition field, object? value)
    {
        if (value is null or DBNull) return DBNull.Value;

        if (value is string text && string.IsNullOrWhiteSpace(text)) return DBNull.Value;

        try
        {
            return field.FieldType switch
            {
                FieldType.Link => value as Guid? ?? Guid.Parse(value.ToString()!),
                FieldType.Int => Convert.ToInt32(value, CultureInfo.InvariantCulture),
                FieldType.Float or FieldType.Currency =>
                    Convert.ToDecimal(value, CultureInfo.InvariantCulture),
                FieldType.Date or FieldType.DateTime =>
                    value as DateTime? ?? DateTime.Parse(
                        value.ToString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal),
                FieldType.Check => value as bool? ?? Convert.ToBoolean(value, CultureInfo.InvariantCulture),
                _ => value
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            throw new ExpressionCompilationException(
                $"Value '{value}' is not valid for field '{field.FieldName}' of type {field.FieldType}.");
        }
    }

    /// <summary>
    /// A parent reference arrives as a string like any other id. An explicit null means
    /// "move to the top level", which is a legitimate thing to ask for.
    /// </summary>
    private static object CoerceParentId(object? value)
    {
        if (value is null or DBNull) return DBNull.Value;
        if (value is Guid guid) return guid;

        var text = value.ToString();
        if (string.IsNullOrWhiteSpace(text)) return DBNull.Value;

        return Guid.TryParse(text, out var parsed)
            ? parsed
            : throw new ExpressionCompilationException("parent_id must be a record id.");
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
        // Always returned: it is the token a caller sends back to prove it is updating the
        // version of the record it actually read.
        Add("modified_at");
        // A tree record's place in the hierarchy is part of the record, not metadata about
        // it, so a caller that reads one gets its parent too.
        if (_entity.IsTree) Add("parent_id");
        foreach (var field in _selectedFields) Add(field);
        foreach (var key in SortKeys) Add(key.Field);

        // A Table field has no column to select. Filtering here rather than at each call
        // site means no caller has to remember that its data lives elsewhere.
        wanted.RemoveAll(name =>
            _fieldLookup.TryGetValue(name, out var f) && f.FieldType == FieldType.Table);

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
