using Hera.Core.Expressions;
using Hera.Core.Metadata;

namespace Hera.Core.Tests;

public class ExpressionSqlCompilerTests
{
    private static List<FieldDefinition> Fields() => new()
    {
        new FieldDefinition
        {
            FieldName = "first_name", Label = "First Name",
            FieldType = FieldType.Text, StorageMode = StorageMode.Column
        },
        new FieldDefinition
        {
            FieldName = "amount", Label = "Amount",
            FieldType = FieldType.Currency, StorageMode = StorageMode.Column
        },
        new FieldDefinition
        {
            FieldName = "phone", Label = "Phone",
            FieldType = FieldType.Data, StorageMode = StorageMode.JsonbKey
        },
        new FieldDefinition
        {
            FieldName = "visits", Label = "Visits",
            FieldType = FieldType.Int, StorageMode = StorageMode.JsonbKey
        }
    };

    private static (string Sql, Dictionary<string, object> Parameters) Compile(string expression)
    {
        var parameters = new Dictionary<string, object>();
        var sql = new ExpressionSqlCompiler(Fields(), parameters)
            .Compile(new ExpressionParser(expression).Parse());
        return (sql, parameters);
    }

    [Fact]
    public void Comparison_binds_the_literal_as_a_parameter()
    {
        var (sql, parameters) = Compile("first_name == 'Jane'");

        Assert.Equal("(\"first_name\" = @flt0)", sql);
        Assert.Equal("Jane", parameters["flt0"]);
    }

    [Fact]
    public void Literal_never_appears_inline_in_the_sql()
    {
        var (sql, _) = Compile("first_name == 'Jane'");

        Assert.DoesNotContain("Jane", sql);
    }

    [Theory]
    [InlineData("==", "=")]
    [InlineData("!=", "<>")]
    [InlineData(">", ">")]
    [InlineData("<", "<")]
    [InlineData(">=", ">=")]
    [InlineData("<=", "<=")]
    public void Operators_map_to_their_sql_equivalents(string input, string expected)
    {
        var (sql, _) = Compile($"amount {input} 10");

        Assert.Equal($"(\"amount\" {expected} @flt0)", sql);
    }

    [Fact]
    public void And_combines_both_sides()
    {
        var (sql, parameters) = Compile("first_name == 'Jane' and amount > 100");

        Assert.Equal("((\"first_name\" = @flt0) AND (\"amount\" > @flt1))", sql);
        Assert.Equal(2, parameters.Count);
    }

    [Fact]
    public void Or_combines_both_sides()
    {
        var (sql, _) = Compile("first_name == 'Jane' or first_name == 'John'");

        Assert.Equal("((\"first_name\" = @flt0) OR (\"first_name\" = @flt1))", sql);
    }

    [Fact]
    public void Parentheses_control_grouping()
    {
        var (sql, _) = Compile("(first_name == 'Jane' or first_name == 'John') and amount > 5");

        Assert.Equal(
            "(((\"first_name\" = @flt0) OR (\"first_name\" = @flt1)) AND (\"amount\" > @flt2))",
            sql);
    }

    [Fact]
    public void Jsonb_field_is_read_out_of_custom_data()
    {
        var (sql, _) = Compile("phone == '555-1234'");

        Assert.Equal("((\"custom_data\"->>'phone') = @flt0)", sql);
    }

    [Fact]
    public void Numeric_jsonb_field_is_cast_so_it_does_not_compare_as_text()
    {
        // Without the cast Postgres compares '9' > '10' lexicographically and gets it wrong.
        var (sql, _) = Compile("visits > 10");

        Assert.Equal("((\"custom_data\"->>'visits')::bigint > @flt0)", sql);
    }

    [Fact]
    public void Currency_literal_is_bound_as_a_decimal_not_a_string()
    {
        var (_, parameters) = Compile("amount >= 12.5");

        Assert.Equal(12.5m, Assert.IsType<decimal>(parameters["flt0"]));
    }

    [Fact]
    public void Int_literal_is_narrowed_from_the_parsers_double()
    {
        var (_, parameters) = Compile("visits == 3");

        Assert.Equal(3L, Assert.IsType<long>(parameters["flt0"]));
    }

    [Fact]
    public void System_columns_are_queryable()
    {
        var (sql, _) = Compile("id == 'x'");

        Assert.Equal("(\"id\" = @flt0)", sql);
    }

    [Fact]
    public void Unknown_field_is_rejected()
    {
        var ex = Assert.Throws<ExpressionCompilationException>(() => Compile("nope == 'x'"));

        Assert.Contains("Unknown field", ex.Message);
    }

    [Fact]
    public void Field_name_carrying_sql_is_rejected_rather_than_interpolated()
    {
        // The parser stops at the quote, so this arrives as an identifier that must not
        // be trusted. Either outcome is safe; what matters is that it never reaches the SQL.
        Assert.Throws<ExpressionCompilationException>(
            () => Compile("first_name\"; DROP TABLE ent_contact; -- == 'x'"));
    }

    [Fact]
    public void Value_that_does_not_fit_its_field_type_is_rejected()
    {
        var ex = Assert.Throws<ExpressionCompilationException>(() => Compile("visits == 'not-a-number'"));

        Assert.Contains("not valid for field", ex.Message);
    }

    [Fact]
    public void Context_variable_binds_as_a_value_not_a_column()
    {
        var parameters = new Dictionary<string, object>();
        var userId = Guid.NewGuid();
        var sql = new ExpressionSqlCompiler(
                Fields(), parameters, "flt",
                new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["current_user"] = userId })
            .Compile(new ExpressionParser("first_name == current_user").Parse());

        Assert.Equal("(\"first_name\" = @flt0)", sql);
        Assert.Equal(userId, parameters["flt0"]);
    }

    [Fact]
    public void Context_variable_is_rejected_when_not_supplied()
    {
        // Without a context it is just an unknown identifier, and must not become a column.
        Assert.Throws<ExpressionCompilationException>(() => Compile("first_name == current_user"));
    }

    [Fact]
    public void Referenced_fields_are_collected_from_both_sides_and_nested_terms()
    {
        var ast = new ExpressionParser("(first_name == 'a' or phone == 'b') and visits > 2").Parse();

        var referenced = ExpressionSqlCompiler.ReferencedFields(ast);

        Assert.Equal(
            new[] { "first_name", "phone", "visits" }.OrderBy(x => x),
            referenced.OrderBy(x => x));
    }
}
