using System.Text;
using System.Text.Json;

namespace Hera.Infrastructure.Services;

/// <summary>
/// Encodes and decodes the opaque pagination token.
///
/// The token carries the sort-key values of the last row on the page, which is what
/// makes this keyset pagination rather than OFFSET: the next page is found by seeking
/// past those values, so results stay correct and cheap even when rows are inserted
/// or deleted between requests.
///
/// Values are carried as strings and coerced back to their field's type on use, so the
/// token format does not depend on JSON's limited type system.
/// </summary>
public static class Cursor
{
    public static string Encode(IReadOnlyList<string?> values)
    {
        var json = JsonSerializer.Serialize(values);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    /// <summary>
    /// Decodes a token, or returns null when there is none.
    ///
    /// A token that does not decode at all is a client error and throws, rather than being
    /// treated as "start from the beginning" — silently restarting is how a paging client
    /// ends up in an infinite loop, reading page one forever without ever being told why.
    ///
    /// A token that decodes but no longer matches any row is a different case and is fine:
    /// the seek is by value, so a page whose anchor row was deleted simply continues from
    /// where those values would have been.
    /// </summary>
    public static IReadOnlyList<string?>? TryDecode(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return null;
        }

        try
        {
            var padded = cursor.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            var values = JsonSerializer.Deserialize<List<string?>>(json);

            if (values == null)
            {
                throw new InvalidValueException("The pagination cursor is not valid.");
            }

            return values;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or DecoderFallbackException)
        {
            throw new InvalidValueException("The pagination cursor is not valid.");
        }
    }
}
