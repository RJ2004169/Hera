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
    /// Returns null for a token that is absent or malformed. A bad cursor is treated as
    /// "start from the beginning" rather than an error, since tokens are opaque to callers
    /// and can legitimately go stale.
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
            return JsonSerializer.Deserialize<List<string?>>(json);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or DecoderFallbackException)
        {
            return null;
        }
    }
}
