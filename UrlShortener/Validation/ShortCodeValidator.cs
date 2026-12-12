using System.Text.RegularExpressions;

namespace UrlShortener.Validation;

public static class ShortCodeValidator
{
    private static readonly Regex ShortCodeRegex = new(
        "^[a-zA-Z0-9_-]{1,16}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsValid(string? shortCode)
    {
        return !string.IsNullOrWhiteSpace(shortCode)
            && !shortCode.EndsWith('\n')
            && ShortCodeRegex.IsMatch(shortCode);
    }
}
