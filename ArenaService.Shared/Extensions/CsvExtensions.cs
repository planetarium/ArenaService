namespace ArenaService.Shared.Extensions;

public static class CsvExtensions
{
    private static readonly char[] FormulaPrefixes = { '=', '+', '-', '@', '\t', '\r' };
    private static readonly char[] CharactersToQuote = { ',', '"', '\r', '\n' };

    /// <summary>
    /// Escapes a user-supplied value for a CSV cell. A value a spreadsheet would read as a
    /// formula gets a leading <c>'</c>, and a value with a separator, quote or line break is
    /// quoted as RFC 4180 describes.
    /// </summary>
    public static string ToCsvField(this string value)
    {
        if (value.Length > 0 && Array.IndexOf(FormulaPrefixes, value[0]) >= 0)
        {
            value = "'" + value;
        }

        return value.IndexOfAny(CharactersToQuote) >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }
}
