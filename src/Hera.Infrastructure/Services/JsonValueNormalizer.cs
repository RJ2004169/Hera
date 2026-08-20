using System.Text.Json;

namespace Hera.Infrastructure.Services;

/// <summary>A value the caller sent that cannot be stored. A client error, not a fault.</summary>
public class InvalidValueException : Exception
{
    public InvalidValueException(string message) : base(message) { }
}

/// <summary>
/// ASP.NET Core binds a loosely-typed JSON body to Dictionary&lt;string, object&gt; using boxed
/// JsonElement values, not native CLR types. Handing a JsonElement straight to Npgsql
/// serialises it with its JSON quoting intact, so the string John lands in a text column as
/// the six characters "John" — and compounds on every read-modify-write cycle.
///
/// Anything accepting a JSON body destined for the database goes through here first.
/// </summary>
public static class JsonValueNormalizer
{
    public static Dictionary<string, object> Normalize(IDictionary<string, object> values)
    {
        var result = new Dictionary<string, object>();
        foreach (var (key, value) in values)
        {
            result[key] = NormalizeValue(value);
        }
        return result;
    }

    public static object NormalizeValue(object? value)
    {
        if (value is null)
        {
            return DBNull.Value;
        }

        if (value is not JsonElement element)
        {
            return value;
        }

        return element.ValueKind switch
        {
            JsonValueKind.String => NormalizeString(element),
            JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => DBNull.Value,
            _ => element.GetRawText()
        };
    }

    /// <summary>
    /// An empty string from a form is an absent value, not an empty one — writing "" into a
    /// uuid or numeric column fails, and into a text column it is rarely what was meant.
    /// </summary>
    private static object NormalizeString(JsonElement element)
    {
        var text = element.GetString();
        if (string.IsNullOrEmpty(text)) return DBNull.Value;

        // Postgres text columns cannot hold a NUL. Left alone it reaches the driver and
        // surfaces as a 500 quoting an encoding error, which tells the caller nothing
        // useful about what they actually sent.
        if (text.IndexOf('\0') >= 0)
        {
            throw new InvalidValueException("A text value cannot contain a null character.");
        }

        return text;
    }

    /// <summary>
    /// Reads a JSON array of objects, as sent for a child-table field.
    /// </summary>
    public static List<Dictionary<string, object>> AsRowList(object? value)
    {
        var rows = new List<Dictionary<string, object>>();

        if (value is not JsonElement element || element.ValueKind != JsonValueKind.Array)
        {
            return rows;
        }

        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var row = new Dictionary<string, object>();
            foreach (var property in item.EnumerateObject())
            {
                row[property.Name] = NormalizeValue(property.Value);
            }
            rows.Add(row);
        }

        return rows;
    }
}
