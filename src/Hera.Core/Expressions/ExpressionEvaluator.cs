using System.Globalization;

namespace Hera.Core.Expressions;

/// <summary>
/// Evaluates a parsed expression against a record in memory — the authoritative check that
/// runs at save time.
///
/// The plan called for NCalc here. NCalc has its own grammar, so using it would mean either
/// translating this AST into NCalc syntax or parsing the same text twice with two different
/// parsers. Either way there would be two grammars that have to agree forever, which is the
/// drift risk the whole single-grammar design exists to avoid. Walking the AST we already
/// have is less code and cannot disagree with <see cref="ExpressionSqlCompiler"/>, because
/// both consume the output of the same parser.
/// </summary>
public static class ExpressionEvaluator
{
    /// <summary>
    /// Evaluates an expression to true or false.
    ///
    /// Comparisons involving a missing or null operand are false, except <c>!=</c> which is
    /// true — the same three-valued logic SQL applies, so a rule behaves the same whether it
    /// runs here or as a WHERE clause.
    /// </summary>
    public static bool EvaluateBoolean(
        Expression expression,
        IReadOnlyDictionary<string, object?> record,
        IReadOnlyDictionary<string, object?>? context = null)
    {
        return expression switch
        {
            BinaryExpression binary => EvaluateBinary(binary, record, context),
            _ => IsTruthy(ResolveValue(expression, record, context))
        };
    }

    private static bool EvaluateBinary(
        BinaryExpression binary,
        IReadOnlyDictionary<string, object?> record,
        IReadOnlyDictionary<string, object?>? context)
    {
        switch (binary.Operator.ToLowerInvariant())
        {
            case "and":
                return EvaluateBoolean(binary.Left, record, context)
                       && EvaluateBoolean(binary.Right, record, context);
            case "or":
                return EvaluateBoolean(binary.Left, record, context)
                       || EvaluateBoolean(binary.Right, record, context);
        }

        var left = ResolveValue(binary.Left, record, context);
        var right = ResolveValue(binary.Right, record, context);

        return Compare(binary.Operator, left, right);
    }

    private static bool Compare(string op, object? left, object? right)
    {
        if (left is null || right is null)
        {
            // Only equality is meaningful against an absent value.
            return op switch
            {
                "==" => left is null && right is null,
                "!=" => !(left is null && right is null),
                _ => false
            };
        }

        var order = CompareValues(left, right);

        return op switch
        {
            "==" => order == 0,
            "!=" => order != 0,
            ">" => order > 0,
            "<" => order < 0,
            ">=" => order >= 0,
            "<=" => order <= 0,
            _ => throw new ExpressionCompilationException($"Unsupported operator '{op}'.")
        };
    }

    /// <summary>
    /// Orders two values, preferring a numeric comparison so that a Currency column holding
    /// 9 does not sort after a literal 10 the way a string comparison would.
    /// </summary>
    private static int CompareValues(object left, object right)
    {
        if (TryAsDecimal(left, out var leftNumber) && TryAsDecimal(right, out var rightNumber))
        {
            return leftNumber.CompareTo(rightNumber);
        }

        if (TryAsDate(left, out var leftDate) && TryAsDate(right, out var rightDate))
        {
            return leftDate.CompareTo(rightDate);
        }

        if (left is bool leftBool && TryAsBool(right, out var rightBool))
        {
            return leftBool.CompareTo(rightBool);
        }

        return string.Compare(AsText(left), AsText(right), StringComparison.Ordinal);
    }

    private static object? ResolveValue(
        Expression expression,
        IReadOnlyDictionary<string, object?> record,
        IReadOnlyDictionary<string, object?>? context)
    {
        switch (expression)
        {
            case LiteralExpression literal:
                return literal.Value;

            case FieldExpression field:
                // Context variables such as current_user shadow record fields, matching how
                // the SQL compiler resolves them.
                if (context != null && context.TryGetValue(field.FieldName, out var contextValue))
                {
                    return contextValue;
                }
                return record.TryGetValue(field.FieldName, out var value) ? Denull(value) : null;

            case BinaryExpression nested:
                return EvaluateBoolean(nested, record, context);

            default:
                return null;
        }
    }

    private static object? Denull(object? value) => value is DBNull ? null : value;

    private static bool IsTruthy(object? value) => value switch
    {
        null => false,
        bool b => b,
        string s => s.Length > 0,
        _ => TryAsDecimal(value, out var number) ? number != 0 : true
    };

    private static bool TryAsDecimal(object value, out decimal result)
    {
        switch (value)
        {
            case decimal d: result = d; return true;
            case int i: result = i; return true;
            case long l: result = l; return true;
            case double dbl: result = (decimal)dbl; return true;
            case float f: result = (decimal)f; return true;
            case short s: result = s; return true;
            case string text when decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed):
                result = parsed;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static bool TryAsDate(object value, out DateTime result)
    {
        switch (value)
        {
            case DateTime dt: result = dt; return true;
            case DateTimeOffset dto: result = dto.UtcDateTime; return true;
            case string text when DateTime.TryParse(
                text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed):
                result = parsed;
                return true;
            default:
                result = default;
                return false;
        }
    }

    private static bool TryAsBool(object value, out bool result)
    {
        switch (value)
        {
            case bool b: result = b; return true;
            case string text when bool.TryParse(text, out var parsed): result = parsed; return true;
            default: result = false; return false;
        }
    }

    private static string AsText(object value) => value switch
    {
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
