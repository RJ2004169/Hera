using System.Globalization;

namespace Hera.Core.Expressions;

/// <summary>
/// Everything an expression can see: the record's own values, any context variables, and
/// the child collections it may aggregate over.
/// </summary>
public sealed class EvaluationScope
{
    public IReadOnlyDictionary<string, object?> Record { get; init; }
        = new Dictionary<string, object?>();

    /// <summary>Names like <c>current_user</c>, which shadow record fields.</summary>
    public IReadOnlyDictionary<string, object?> Variables { get; init; }
        = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Child rows keyed by the Table field that holds them.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> Children { get; init; }
        = new Dictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>>(
            StringComparer.OrdinalIgnoreCase);
}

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
        return EvaluateBoolean(expression, new EvaluationScope
        {
            Record = record,
            Variables = context ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        });
    }

    /// <summary>Convenience for building a scope that includes child collections.</summary>
    public sealed class ScopeBuilder
    {
        private readonly IReadOnlyDictionary<string, object?> _record;
        private readonly IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> _children;

        public ScopeBuilder(
            IReadOnlyDictionary<string, object?> record,
            IReadOnlyDictionary<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> children)
        {
            _record = record;
            _children = children;
        }

        public EvaluationScope Build() => new() { Record = _record, Children = _children };
    }

    public static bool EvaluateBoolean(Expression expression, EvaluationScope scope)
    {
        return expression switch
        {
            BinaryExpression binary => EvaluateBinary(binary, scope),
            _ => IsTruthy(ResolveValue(expression, scope))
        };
    }

    private static bool EvaluateBinary(BinaryExpression binary, EvaluationScope scope)
    {
        switch (binary.Operator.ToLowerInvariant())
        {
            case "and":
                return EvaluateBoolean(binary.Left, scope) && EvaluateBoolean(binary.Right, scope);
            case "or":
                return EvaluateBoolean(binary.Left, scope) || EvaluateBoolean(binary.Right, scope);
        }

        return Compare(binary.Operator, ResolveValue(binary.Left, scope), ResolveValue(binary.Right, scope));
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

    private static object? ResolveValue(Expression expression, EvaluationScope scope)
    {
        switch (expression)
        {
            case LiteralExpression literal:
                return literal.Value;

            case FieldExpression field:
                // Context variables such as current_user shadow record fields, matching how
                // the SQL compiler resolves them.
                if (scope.Variables.TryGetValue(field.FieldName, out var contextValue))
                {
                    return contextValue;
                }
                return scope.Record.TryGetValue(field.FieldName, out var value) ? Denull(value) : null;

            case AggregateExpression aggregate:
                return Aggregate(aggregate, scope);

            case BinaryExpression nested:
                return EvaluateBoolean(nested, scope);

            default:
                return null;
        }
    }

    /// <summary>
    /// Folds a child collection down to one value.
    ///
    /// An absent collection aggregates to null rather than zero, so a rule is skipped
    /// instead of being judged against rows nobody sent. An empty collection is different:
    /// it genuinely sums to zero, which is what makes an emptied invoice fail a
    /// total-matches-lines rule rather than silently pass.
    /// </summary>
    private static object? Aggregate(AggregateExpression aggregate, EvaluationScope scope)
    {
        if (!scope.Children.TryGetValue(aggregate.Collection, out var rows))
        {
            return null;
        }

        if (string.Equals(aggregate.Function, "count", StringComparison.OrdinalIgnoreCase))
        {
            return (decimal)rows.Count;
        }

        var numbers = new List<decimal>();
        foreach (var row in rows)
        {
            if (aggregate.Field == null) continue;
            if (!row.TryGetValue(aggregate.Field, out var raw)) continue;

            var value = Denull(raw);
            if (value != null && TryAsDecimal(value, out var number))
            {
                numbers.Add(number);
            }
        }

        return aggregate.Function.ToLowerInvariant() switch
        {
            // Summing nothing is zero; taking the minimum of nothing is not a number.
            "sum" => numbers.Count == 0 ? 0m : numbers.Sum(),
            "min" => numbers.Count == 0 ? null : numbers.Min(),
            "max" => numbers.Count == 0 ? null : numbers.Max(),
            "avg" => numbers.Count == 0 ? null : numbers.Average(),
            _ => throw new ExpressionCompilationException(
                $"Unsupported aggregate '{aggregate.Function}'.")
        };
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
