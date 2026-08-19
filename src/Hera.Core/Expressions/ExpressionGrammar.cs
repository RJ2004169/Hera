namespace Hera.Core.Expressions;

/// <summary>
/// Simple expression grammar for filters, validation, and permissions.
/// Supports: field comparisons and boolean combinators, no function calls.
/// Example: customer_type == 'Wholesale' and discount > 5
/// </summary>
public enum TokenType
{
    // Literals
    String,
    Number,
    Identifier,

    // Operators
    Equal,           // ==
    NotEqual,        // !=
    GreaterThan,     // >
    LessThan,        // <
    GreaterOrEqual,  // >=
    LessOrEqual,     // <=
    And,             // and
    Or,              // or

    // Delimiters
    LeftParen,       // (
    RightParen,      // )

    // Special
    Eof,
    Unknown
}

public class Token
{
    public TokenType Type { get; set; }
    public string Value { get; set; } = string.Empty;
    public int Position { get; set; }
}

public abstract class Expression
{
}

public class BinaryExpression : Expression
{
    public Expression Left { get; set; } = null!;
    public string Operator { get; set; } = null!;
    public Expression Right { get; set; } = null!;
}

public class LiteralExpression : Expression
{
    public object Value { get; set; } = null!;
}

public class FieldExpression : Expression
{
    public string FieldName { get; set; } = null!;
}

public class ExpressionLexer
{
    private readonly string _input;
    private int _position;

    public ExpressionLexer(string input)
    {
        _input = input ?? string.Empty;
        _position = 0;
    }

    public List<Token> Tokenize()
    {
        var tokens = new List<Token>();

        while (_position < _input.Length)
        {
            SkipWhitespace();
            if (_position >= _input.Length) break;

            var token = ReadToken();
            if (token.Type != TokenType.Unknown)
            {
                tokens.Add(token);
            }
        }

        tokens.Add(new Token { Type = TokenType.Eof, Position = _position });
        return tokens;
    }

    private void SkipWhitespace()
    {
        while (_position < _input.Length && char.IsWhiteSpace(_input[_position]))
        {
            _position++;
        }
    }

    private Token ReadToken()
    {
        var start = _position;
        var ch = _input[_position];

        // String literal
        if (ch == '\'' || ch == '"')
        {
            return ReadString(ch);
        }

        // Number
        if (char.IsDigit(ch))
        {
            return ReadNumber();
        }

        // Identifier or keyword
        if (char.IsLetter(ch) || ch == '_')
        {
            return ReadIdentifier();
        }

        // Operators and delimiters
        if (ch == '(')
        {
            _position++;
            return new Token { Type = TokenType.LeftParen, Value = "(", Position = start };
        }

        if (ch == ')')
        {
            _position++;
            return new Token { Type = TokenType.RightParen, Value = ")", Position = start };
        }

        // Two-character operators
        if (_position + 1 < _input.Length)
        {
            var twoChar = _input.Substring(_position, 2);
            if (twoChar == "==")
            {
                _position += 2;
                return new Token { Type = TokenType.Equal, Value = "==", Position = start };
            }
            if (twoChar == "!=")
            {
                _position += 2;
                return new Token { Type = TokenType.NotEqual, Value = "!=", Position = start };
            }
            if (twoChar == ">=")
            {
                _position += 2;
                return new Token { Type = TokenType.GreaterOrEqual, Value = ">=", Position = start };
            }
            if (twoChar == "<=")
            {
                _position += 2;
                return new Token { Type = TokenType.LessOrEqual, Value = "<=", Position = start };
            }
        }

        // Single-character operators
        if (ch == '>')
        {
            _position++;
            return new Token { Type = TokenType.GreaterThan, Value = ">", Position = start };
        }

        if (ch == '<')
        {
            _position++;
            return new Token { Type = TokenType.LessThan, Value = "<", Position = start };
        }

        _position++;
        return new Token { Type = TokenType.Unknown, Value = ch.ToString(), Position = start };
    }

    private Token ReadString(char quote)
    {
        var start = _position;
        _position++; // Skip opening quote

        var value = new System.Text.StringBuilder();
        while (_position < _input.Length && _input[_position] != quote)
        {
            value.Append(_input[_position]);
            _position++;
        }

        if (_position < _input.Length)
        {
            _position++; // Skip closing quote
        }

        return new Token { Type = TokenType.String, Value = value.ToString(), Position = start };
    }

    private Token ReadNumber()
    {
        var start = _position;
        var value = new System.Text.StringBuilder();

        while (_position < _input.Length && (char.IsDigit(_input[_position]) || _input[_position] == '.'))
        {
            value.Append(_input[_position]);
            _position++;
        }

        return new Token { Type = TokenType.Number, Value = value.ToString(), Position = start };
    }

    private Token ReadIdentifier()
    {
        var start = _position;
        var value = new System.Text.StringBuilder();

        while (_position < _input.Length && (char.IsLetterOrDigit(_input[_position]) || _input[_position] == '_'))
        {
            value.Append(_input[_position]);
            _position++;
        }

        var text = value.ToString();
        var type = text.ToLower() switch
        {
            "and" => TokenType.And,
            "or" => TokenType.Or,
            _ => TokenType.Identifier
        };

        return new Token { Type = type, Value = text, Position = start };
    }
}

public class ExpressionParser
{
    private readonly List<Token> _tokens;
    private int _position;

    public ExpressionParser(string expression)
    {
        var lexer = new ExpressionLexer(expression);
        _tokens = lexer.Tokenize();
        _position = 0;
    }

    public Expression Parse()
    {
        return ParseOr();
    }

    private Expression ParseOr()
    {
        var left = ParseAnd();

        while (CurrentToken().Type == TokenType.Or)
        {
            Advance(); // consume 'or'
            var right = ParseAnd();
            left = new BinaryExpression { Left = left, Operator = "or", Right = right };
        }

        return left;
    }

    private Expression ParseAnd()
    {
        var left = ParseComparison();

        while (CurrentToken().Type == TokenType.And)
        {
            Advance(); // consume 'and'
            var right = ParseComparison();
            left = new BinaryExpression { Left = left, Operator = "and", Right = right };
        }

        return left;
    }

    private Expression ParseComparison()
    {
        var left = ParsePrimary();

        var opToken = CurrentToken();
        if (opToken.Type is TokenType.Equal or TokenType.NotEqual or TokenType.GreaterThan
            or TokenType.LessThan or TokenType.GreaterOrEqual or TokenType.LessOrEqual)
        {
            var op = opToken.Value;
            Advance();
            var right = ParsePrimary();
            return new BinaryExpression { Left = left, Operator = op, Right = right };
        }

        return left;
    }

    private Expression ParsePrimary()
    {
        var token = CurrentToken();

        if (token.Type == TokenType.LeftParen)
        {
            Advance();
            var expr = ParseOr();
            if (CurrentToken().Type == TokenType.RightParen)
            {
                Advance();
            }
            return expr;
        }

        if (token.Type == TokenType.String)
        {
            Advance();
            return new LiteralExpression { Value = token.Value };
        }

        if (token.Type == TokenType.Number)
        {
            Advance();
            return new LiteralExpression { Value = double.Parse(token.Value) };
        }

        if (token.Type == TokenType.Identifier)
        {
            Advance();
            return new FieldExpression { FieldName = token.Value };
        }

        throw new InvalidOperationException($"Unexpected token: {token.Value}");
    }

    private Token CurrentToken()
    {
        return _position < _tokens.Count ? _tokens[_position] : new Token { Type = TokenType.Eof };
    }

    private void Advance()
    {
        _position++;
    }
}
