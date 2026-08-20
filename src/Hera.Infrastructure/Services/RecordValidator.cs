using System.Data.Common;
using System.Globalization;
using Hera.Core.Expressions;
using Hera.Core.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hera.Infrastructure.Services;

/// <summary>One thing wrong with a record, addressed to a specific field where possible.</summary>
public record ValidationError(string Field, string Message);

/// <summary>
/// Enforces a record's constraints on the server.
///
/// The client already checks most of this, but client-side validation is a convenience for
/// humans, not a constraint on data: anything calling the API directly bypasses it entirely.
/// This is the check that actually holds.
///
/// Ordered deliberately — required, then type, then range, then custom expressions — so a
/// caller who omitted a field is told that, rather than getting a confusing type error from
/// the empty value that followed.
/// </summary>
public class RecordValidator
{
    private readonly HeraDbContext _context;

    public RecordValidator(HeraDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Validates one record's submitted values.
    ///
    /// <paramref name="isPartialUpdate"/> changes what a missing field means: on create, an
    /// absent required field is an error; on a PATCH it simply is not being changed, and the
    /// value already stored stays as it is.
    /// </summary>
    /// <summary>
    /// System columns a caller may echo back without it being a mistake. A form that loaded
    /// a record and posts it whole will include these; a misspelled field name will not.
    /// </summary>
    private static readonly HashSet<string> EchoableColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "created_at", "modified_at", "workflow_state", "amended_from", "parent_id", "idx"
    };

    public async Task<List<ValidationError>> ValidateAsync(
        EntityDefinition entity,
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyDictionary<string, object> values,
        bool isPartialUpdate,
        Guid? existingRecordId = null,
        IReadOnlyDictionary<string, List<Dictionary<string, object>>>? childRows = null)
    {
        var errors = new List<ValidationError>();

        // A name that matches no field was silently dropped before this, which meant a typo
        // looked exactly like a successful save. In a system where fields are defined at
        // runtime, that is the difference between "you renamed it" and "your data is gone".
        var known = fields.Select(f => f.FieldName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in values.Keys)
        {
            if (!known.Contains(name) && !EchoableColumns.Contains(name))
            {
                errors.Add(new ValidationError(
                    name, $"'{entity.Name}' has no field named '{name}'."));
            }
        }

        foreach (var field in fields)
        {
            if (field.FieldType == FieldType.Table) continue;

            var present = values.TryGetValue(field.FieldName, out var raw);
            var value = present ? Denull(raw) : null;

            if (!present)
            {
                // Absent on a create means the caller never supplied it; absent on a patch
                // means they are not touching it.
                if (!isPartialUpdate && field.IsRequired)
                {
                    errors.Add(new ValidationError(field.FieldName, $"{field.Label} is required."));
                }
                continue;
            }

            if (value is null)
            {
                if (field.IsRequired)
                {
                    errors.Add(new ValidationError(field.FieldName, $"{field.Label} is required."));
                }
                continue;
            }

            var typeError = CheckType(field, value);
            if (typeError != null)
            {
                errors.Add(typeError);
                continue;
            }

            var rangeError = CheckRange(field, value);
            if (rangeError != null)
            {
                errors.Add(rangeError);
                continue;
            }

            var formatError = CheckFormat(field, value);
            if (formatError != null)
            {
                errors.Add(formatError);
                continue;
            }

            if (field.IsUnique && await IsDuplicateAsync(entity, field, value, existingRecordId))
            {
                errors.Add(new ValidationError(
                    field.FieldName, $"{field.Label} must be unique; '{value}' is already used."));
            }
        }

        errors.AddRange(EvaluateFieldExpressions(fields, values, childRows));

        return errors;
    }

    private static object? Denull(object? value)
    {
        if (value is null or DBNull) return null;
        if (value is string text && string.IsNullOrWhiteSpace(text)) return null;
        return value;
    }

    private static ValidationError? CheckType(FieldDefinition field, object value)
    {
        var text = value as string;
        var ok = field.FieldType switch
        {
            FieldType.Int => TryInt(value),
            FieldType.Float or FieldType.Currency => TryDecimal(value, out _),
            FieldType.Date or FieldType.DateTime => TryDate(value),
            FieldType.Check => value is bool || (text != null && bool.TryParse(text, out _)),
            FieldType.Link => value is Guid || (text != null && Guid.TryParse(text, out _)),
            FieldType.Select => field.Options == null
                                || field.Options.Split(',').Select(o => o.Trim())
                                    .Contains(value.ToString(), StringComparer.OrdinalIgnoreCase),
            _ => true
        };

        if (ok) return null;

        var expectation = field.FieldType switch
        {
            FieldType.Int => "a whole number",
            FieldType.Float or FieldType.Currency => "a number",
            FieldType.Date or FieldType.DateTime => "a date",
            FieldType.Check => "true or false",
            FieldType.Link => "a record id",
            FieldType.Select => $"one of: {field.Options}",
            _ => field.FieldType.ToString()
        };

        return new ValidationError(field.FieldName, $"{field.Label} must be {expectation}.");
    }

    /// <summary>
    /// Checks what the column itself would reject. numeric(19, precision) silently rounds a
    /// value with too many decimals rather than failing, so catching it here is the
    /// difference between the caller being told and the number quietly changing.
    /// </summary>
    private static ValidationError? CheckRange(FieldDefinition field, object value)
    {
        if (field.FieldType is not (FieldType.Float or FieldType.Currency)) return null;
        if (!field.Precision.HasValue) return null;
        if (!TryDecimal(value, out var number)) return null;

        var decimals = Math.Max(0, (decimal.GetBits(number)[3] >> 16) & 0xFF);
        if (decimals > field.Precision.Value)
        {
            return new ValidationError(
                field.FieldName,
                $"{field.Label} allows at most {field.Precision.Value} decimal place(s).");
        }

        return null;
    }

    private static readonly System.Text.RegularExpressions.Regex EmailPattern =
        new(@"^[^\s@]+@[^\s@]+\.[^\s@]+$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex PhonePattern =
        new(@"^\+?[0-9][0-9\s\-().]{4,}$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Enforces a declared format. Previously the client guessed at this from the field's
    /// name and the server checked nothing, so a malformed address entered through the API
    /// was simply stored.
    /// </summary>
    private static ValidationError? CheckFormat(FieldDefinition field, object value)
    {
        if (field.Format == FieldFormat.None) return null;

        var text = value.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;

        var ok = field.Format switch
        {
            FieldFormat.Email => EmailPattern.IsMatch(text),
            FieldFormat.Url => Uri.TryCreate(text, UriKind.Absolute, out var uri)
                               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps),
            FieldFormat.Phone => PhonePattern.IsMatch(text),
            _ => true
        };

        if (ok) return null;

        var expectation = field.Format switch
        {
            FieldFormat.Email => "a valid email address",
            FieldFormat.Url => "a valid web address starting http:// or https://",
            FieldFormat.Phone => "a valid phone number",
            _ => field.Format.ToString()
        };

        return new ValidationError(field.FieldName, $"{field.Label} must be {expectation}.");
    }

    /// <summary>
    /// Runs each field's own <c>validation</c> expression against the submitted values.
    ///
    /// Skipped unless every field the rule mentions has an actual value. Two reasons, and
    /// both matter:
    ///
    /// A rule spanning two fields cannot be judged on a patch that changes neither. And an
    /// optional field left blank must not fail its own rule — comparisons against null are
    /// false, so <c>discount_pct &gt;= 0</c> would reject every record that simply has no
    /// discount. Whether a value is required is what <c>IsRequired</c> is for; a rule
    /// constrains a value that exists.
    ///
    /// This matches the client-side check, which already skipped blanks. They have to agree,
    /// or a form saves something the API then refuses.
    /// </summary>
    private static List<ValidationError> EvaluateFieldExpressions(
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyDictionary<string, object> values,
        IReadOnlyDictionary<string, List<Dictionary<string, object>>>? childRows)
    {
        var errors = new List<ValidationError>();
        var record = values.ToDictionary(kv => kv.Key, kv => Denull(kv.Value));

        // Child collections are what an aggregate rule folds over. A rule on a Table field
        // — sum(lines.debit) == sum(lines.credit) — is how a parent asserts something about
        // its own rows, which is otherwise inexpressible.
        var children = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
            StringComparer.OrdinalIgnoreCase);

        if (childRows != null)
        {
            foreach (var (collection, rows) in childRows)
            {
                children[collection] = rows
                    .Select(row => (IReadOnlyDictionary<string, object?>)row
                        .ToDictionary(kv => kv.Key, kv => Denull(kv.Value)))
                    .ToList();
            }
        }

        var scope = new ExpressionEvaluator.ScopeBuilder(record, children).Build();

        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field.ValidationExpression)) continue;

            Expression ast;
            try
            {
                ast = new ExpressionParser(field.ValidationExpression).Parse();
            }
            catch (Exception)
            {
                // A malformed rule is an authoring bug, not a reason to reject the caller's
                // data. Surfacing it against the field is how it gets noticed and fixed.
                errors.Add(new ValidationError(
                    field.FieldName, $"{field.Label} has an invalid validation rule."));
                continue;
            }

            var referenced = ExpressionSqlCompiler.ReferencedFields(ast);
            if (referenced.Any(name => !HasValue(name, record, children)))
            {
                continue;
            }

            if (!ExpressionEvaluator.EvaluateBoolean(ast, scope))
            {
                errors.Add(new ValidationError(
                    field.FieldName, $"{field.Label} does not satisfy: {field.ValidationExpression}"));
            }
        }

        return errors;
    }

    /// <summary>
    /// Whether a rule has enough to judge. A name is satisfied either by a present non-null
    /// field or by a child collection that was actually sent — an empty collection counts,
    /// since "no lines" is a real state a rule should be allowed to reject.
    /// </summary>
    private static bool HasValue(
        string name,
        IReadOnlyDictionary<string, object?> record,
        IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> children)
    {
        if (children.ContainsKey(name)) return true;
        return record.TryGetValue(name, out var value) && value is not null;
    }

    /// <summary>
    /// A unique field is declared UNIQUE in the generated table, so the database would catch
    /// this too — but as a constraint-violation exception that surfaces as a 500 naming a
    /// Postgres index. Checking first turns it into a 400 naming the field.
    /// </summary>
    private async Task<bool> IsDuplicateAsync(
        EntityDefinition entity,
        FieldDefinition field,
        object value,
        Guid? excludeId)
    {
        // Both identifiers come from metadata, never from a caller.
        var column = field.StorageMode == StorageMode.JsonbKey
            ? $"(\"custom_data\"->>'{field.FieldName.Replace("'", "''")}')"
            : $"\"{field.FieldName}\"";

        var sql = $"SELECT 1 FROM \"{entity.TableName}\" WHERE {column} = @value";
        if (excludeId.HasValue)
        {
            sql += " AND \"id\" <> @exclude";
        }
        sql += " LIMIT 1";

        await using var command = CreateCommand(sql);
        AddParameter(command, "value", field.StorageMode == StorageMode.JsonbKey
            ? value.ToString()
            : value);

        if (excludeId.HasValue)
        {
            AddParameter(command, "exclude", excludeId.Value);
        }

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

    private static bool TryInt(object value) =>
        value is int or long or short
        || (TryDecimal(value, out var d) && decimal.Truncate(d) == d);

    private static bool TryDecimal(object value, out decimal result)
    {
        switch (value)
        {
            case decimal d: result = d; return true;
            case int i: result = i; return true;
            case long l: result = l; return true;
            case double dbl: result = (decimal)dbl; return true;
            case string text when decimal.TryParse(
                text, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed):
                result = parsed;
                return true;
            default: result = 0; return false;
        }
    }

    private static bool TryDate(object value) =>
        value is DateTime or DateTimeOffset
        || (value is string text && DateTime.TryParse(
            text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));
}
