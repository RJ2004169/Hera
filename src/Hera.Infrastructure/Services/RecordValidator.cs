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
    public async Task<List<ValidationError>> ValidateAsync(
        EntityDefinition entity,
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyDictionary<string, object> values,
        bool isPartialUpdate,
        Guid? existingRecordId = null)
    {
        var errors = new List<ValidationError>();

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

            if (field.IsUnique && await IsDuplicateAsync(entity, field, value, existingRecordId))
            {
                errors.Add(new ValidationError(
                    field.FieldName, $"{field.Label} must be unique; '{value}' is already used."));
            }
        }

        errors.AddRange(EvaluateFieldExpressions(fields, values));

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

    /// <summary>
    /// Runs each field's own <c>validation</c> expression against the submitted values.
    ///
    /// Only evaluated when every field the expression mentions is present, since a rule like
    /// <c>discount &lt;= limit</c> cannot be judged on a patch that changes neither.
    /// </summary>
    private static List<ValidationError> EvaluateFieldExpressions(
        IReadOnlyList<FieldDefinition> fields,
        IReadOnlyDictionary<string, object> values)
    {
        var errors = new List<ValidationError>();
        var record = values.ToDictionary(kv => kv.Key, kv => Denull(kv.Value));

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
            if (!referenced.All(record.ContainsKey)) continue;

            if (!ExpressionEvaluator.EvaluateBoolean(ast, record))
            {
                errors.Add(new ValidationError(
                    field.FieldName, $"{field.Label} does not satisfy: {field.ValidationExpression}"));
            }
        }

        return errors;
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
