using System.Text.Json.Serialization;

namespace Hera.Core.Expressions;

/// <summary>
/// A parsed expression in a shape the browser can walk.
///
/// The plan called for a second, independently written parser in JavaScript, and accepted
/// keeping two implementations of the grammar aligned as the cost of instant client-side
/// feedback. Shipping the tree instead buys the same instant feedback without that cost:
/// the client needs a small evaluator rather than a lexer and parser, and there stays
/// exactly one implementation of the grammar in the system.
///
/// It also moves failure earlier. A malformed rule is caught when the schema is built,
/// where it can be reported against the field, rather than silently doing nothing in a
/// browser at render time.
/// </summary>
public class ExpressionNode
{
    /// <summary>"binary", "field", or "literal".</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    /// <summary>Comparison or boolean operator, for a binary node.</summary>
    [JsonPropertyName("op")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Op { get; set; }

    [JsonPropertyName("left")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExpressionNode? Left { get; set; }

    [JsonPropertyName("right")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExpressionNode? Right { get; set; }

    /// <summary>Field name, for a field node.</summary>
    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; set; }

    /// <summary>Literal value, for a literal node.</summary>
    [JsonPropertyName("value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Value { get; set; }

    /// <summary>Aggregate function name, for an aggregate node.</summary>
    [JsonPropertyName("fn")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fn { get; set; }

    /// <summary>The child collection an aggregate folds over.</summary>
    [JsonPropertyName("collection")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Collection { get; set; }

    /// <summary>The child field being folded. Absent for count.</summary>
    [JsonPropertyName("field")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Field { get; set; }

    /// <summary>
    /// Converts a parsed expression into its serialisable form. Returns null when the text
    /// does not parse, so a broken rule degrades to "no rule" rather than breaking the
    /// whole schema response.
    /// </summary>
    public static ExpressionNode? TryFrom(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return null;

        try
        {
            return From(new ExpressionParser(expression).Parse());
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static ExpressionNode From(Expression expression) => expression switch
    {
        BinaryExpression binary => new ExpressionNode
        {
            Kind = "binary",
            Op = binary.Operator.ToLowerInvariant(),
            Left = From(binary.Left),
            Right = From(binary.Right)
        },
        FieldExpression field => new ExpressionNode
        {
            Kind = "field",
            Name = field.FieldName
        },
        LiteralExpression literal => new ExpressionNode
        {
            Kind = "literal",
            Value = literal.Value
        },
        AggregateExpression aggregate => new ExpressionNode
        {
            Kind = "aggregate",
            Fn = aggregate.Function,
            Collection = aggregate.Collection,
            Field = aggregate.Field
        },
        _ => throw new ExpressionCompilationException("Unrecognised expression node.")
    };
}
