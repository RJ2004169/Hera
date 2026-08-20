using System.Globalization;
using System.Text.RegularExpressions;
using Hera.Core.Metadata;

namespace Hera.Core.Expressions;

/// <summary>
/// Raised when a filter expression cannot be compiled to SQL — an unknown field,
/// an unsupported operator, or a literal that does not fit its field's type.
/// Callers should surface this as a 400, not a 500: it means the request was bad,
/// not that the server broke.
/// </summary>
public class ExpressionCompilationException : Exception
{
    public ExpressionCompilationException(string message) : base(message) { }
}

/// <summary>
/// Compiles a parsed "simple" expression into a parameterised SQL WHERE fragment.
/// This is one of the four consumers of the shared grammar described in GRAMMAR.md.
///
/// Every literal becomes a bound parameter and every field reference is resolved
/// against the entity's declared fields, so an expression can never inject SQL —
/// an unrecognised identifier is rejected rather than passed through as a column name.
/// </summary>
public class ExpressionSqlCompiler
{
    /// <summary>
    /// Columns every generated table has, which are queryable but are not FieldDefinitions.
    /// Mirrors the system columns emitted by TableGenerationService.
    /// </summary>
    private static readonly HashSet<string> SystemColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "created_at", "modified_at", "workflow_state", "parent_id", "idx"
    };

    private static readonly Regex SafeIdentifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static bool IsSystemColumn(string name) => SystemColumns.Contains(name);

    /// <summary>
    /// Every identifier an expression mentions. Used to check a filter against the fields
    /// a caller may read — without it, someone could narrow in on a hidden field's value
    /// by filtering on it and watching which rows come back.
    /// </summary>
    public static IReadOnlySet<string> ReferencedFields(Expression expression)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Collect(expression, names);
        return names;
    }

    private static void Collect(Expression expression, HashSet<string> names)
    {
        switch (expression)
        {
            case FieldExpression field:
                names.Add(field.FieldName);
                break;
            case AggregateExpression aggregate:
                // The collection is what has to be present for the rule to be judged; the
                // field inside it belongs to the child entity, not this one.
                names.Add(aggregate.Collection);
                break;
            case BinaryExpression binary:
                Collect(binary.Left, names);
                Collect(binary.Right, names);
                break;
        }
    }

    private readonly Dictionary<string, FieldDefinition> _fields;
    private readonly Dictionary<string, object> _parameters;
    private readonly IReadOnlyDictionary<string, object> _contextVariables;
    private readonly string _paramPrefix;
    private int _paramIndex;

    public ExpressionSqlCompiler(
        IEnumerable<FieldDefinition> fields,
        Dictionary<string, object> parameters,
        string paramPrefix = "flt",
        IReadOnlyDictionary<string, object>? contextVariables = null)
    {
        _fields = fields.ToDictionary(f => f.FieldName, StringComparer.OrdinalIgnoreCase);
        _parameters = parameters;
        _paramPrefix = paramPrefix;
        _contextVariables = contextVariables
            ?? new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
    }

    public string Compile(Expression expression) => CompileNode(expression);

    private string CompileNode(Expression expression)
    {
        return expression switch
        {
            BinaryExpression binary => CompileBinary(binary),
            _ => throw new ExpressionCompilationException(
                "A filter must be a comparison or a combination of comparisons.")
        };
    }

    private string CompileBinary(BinaryExpression binary)
    {
        switch (binary.Operator.ToLowerInvariant())
        {
            case "and":
                return $"({CompileNode(binary.Left)} AND {CompileNode(binary.Right)})";
            case "or":
                return $"({CompileNode(binary.Left)} OR {CompileNode(binary.Right)})";
            default:
                return CompileComparison(binary);
        }
    }

    private string CompileComparison(BinaryExpression binary)
    {
        var sqlOperator = binary.Operator switch
        {
            "==" => "=",
            "!=" => "<>",
            ">" => ">",
            "<" => "<",
            ">=" => ">=",
            "<=" => "<=",
            _ => throw new ExpressionCompilationException($"Unsupported operator '{binary.Operator}'.")
        };

        // The field operand supplies the type context used to coerce the literal on
        // the other side and to cast a JSONB extraction to a comparable type.
        var context = ResolveContextField(binary.Left) ?? ResolveContextField(binary.Right);

        var left = CompileOperand(binary.Left, context);
        var right = CompileOperand(binary.Right, context);

        return $"({left} {sqlOperator} {right})";
    }

    private FieldDefinition? ResolveContextField(Expression expression)
    {
        if (expression is FieldExpression field && _fields.TryGetValue(field.FieldName, out var definition))
        {
            return definition;
        }
        return null;
    }

    private string CompileOperand(Expression expression, FieldDefinition? context)
    {
        return expression switch
        {
            // A context variable such as current_user parses as an identifier, so it is
            // checked before falling through to column resolution. It binds as a value,
            // never as a column name.
            FieldExpression ctx when _contextVariables.ContainsKey(ctx.FieldName)
                => BindParameter(_contextVariables[ctx.FieldName]),
            FieldExpression field => CompileColumnReference(field.FieldName),
            LiteralExpression literal => CompileLiteral(literal, context),
            AggregateExpression aggregate => throw new ExpressionCompilationException(
                $"{aggregate.Function}() cannot be used in a filter or permission rule. " +
                "Aggregates over child rows are available in validation rules only."),
            BinaryExpression => throw new ExpressionCompilationException(
                "Nested expressions are not allowed on either side of a comparison."),
            _ => throw new ExpressionCompilationException("Unrecognised expression operand.")
        };
    }

    private string CompileColumnReference(string fieldName) => ResolveColumn(fieldName, _fields);

    /// <summary>
    /// Resolves a caller-supplied field name to a safe SQL column reference, rejecting
    /// anything not declared on the entity. Shared with the query builder so that
    /// <c>filter=</c>, <c>sort=</c>, and <c>fields=</c> all validate identifiers the same way —
    /// none of them may interpolate a caller's string into SQL unchecked.
    /// </summary>
    public static string ResolveColumn(string fieldName, IReadOnlyDictionary<string, FieldDefinition> fields)
    {
        if (!SafeIdentifier.IsMatch(fieldName))
        {
            throw new ExpressionCompilationException($"'{fieldName}' is not a valid field name.");
        }

        if (SystemColumns.Contains(fieldName))
        {
            return $"\"{fieldName.ToLowerInvariant()}\"";
        }

        if (!fields.TryGetValue(fieldName, out var field))
        {
            throw new ExpressionCompilationException($"Unknown field '{fieldName}'.");
        }

        if (field.StorageMode == StorageMode.Column)
        {
            return $"\"{field.FieldName}\"";
        }

        // JSONB values come out of ->> as text, so numeric and date comparisons
        // need an explicit cast or Postgres compares them lexicographically.
        var extraction = $"(\"custom_data\"->>'{field.FieldName.Replace("'", "''")}')";
        var cast = JsonbCastFor(field.FieldType);
        return cast is null ? extraction : $"{extraction}::{cast}";
    }

    private static string? JsonbCastFor(FieldType fieldType) => fieldType switch
    {
        FieldType.Int => "bigint",
        FieldType.Float or FieldType.Currency => "numeric",
        FieldType.Date => "date",
        FieldType.DateTime => "timestamp",
        FieldType.Check => "boolean",
        _ => null
    };

    private string CompileLiteral(LiteralExpression literal, FieldDefinition? context)
        => BindParameter(CoerceLiteral(literal.Value, context));

    private string BindParameter(object value)
    {
        var name = $"{_paramPrefix}{_paramIndex++}";
        _parameters[name] = value;
        return $"@{name}";
    }

    /// <summary>
    /// Converts a parsed literal to the CLR type matching its field, so the database
    /// driver binds it as the right SQL type. The grammar only produces strings and
    /// doubles, which is why, for example, an Int field needs an explicit narrowing.
    /// </summary>
    private static object CoerceLiteral(object value, FieldDefinition? context)
    {
        if (context is null)
        {
            return value;
        }

        var text = value as string;

        try
        {
            switch (context.FieldType)
            {
                case FieldType.Int:
                    return value is double d ? (long)d : long.Parse(text!, CultureInfo.InvariantCulture);

                case FieldType.Float:
                case FieldType.Currency:
                    return value is double f
                        ? (decimal)f
                        : decimal.Parse(text!, CultureInfo.InvariantCulture);

                case FieldType.Date:
                case FieldType.DateTime:
                    return DateTime.Parse(text!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);

                case FieldType.Check:
                    return text is not null ? bool.Parse(text) : Convert.ToBoolean(value);

                default:
                    // Text-shaped fields: a number written unquoted still compares as text.
                    return value is double n
                        ? n.ToString(CultureInfo.InvariantCulture)
                        : value;
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or InvalidCastException)
        {
            throw new ExpressionCompilationException(
                $"Value '{value}' is not valid for field '{context.FieldName}' of type {context.FieldType}.");
        }
    }
}
