using System.Text.RegularExpressions;

namespace WallIServer.Security;

/// <summary>
/// Which characters and lengths values from requests may have. The patterns end with <c>\z</c>, because
/// <c>$</c> also matches before a final line break.
/// </summary>
public static partial class InputRules
{
    public const int MaxTimeZoneLength = 64;
    public const int MaxUrlLength = 160;

    /// <summary>Names of devices and widgets, used as folder and file names.</summary>
    [GeneratedRegex(@"\A[a-z0-9-]{1,32}\z")]
    private static partial Regex Slug();

    /// <summary>Hash of a picture, used as its file name.</summary>
    [GeneratedRegex(@"\A[0-9a-f]{16}\z")]
    private static partial Regex Hash();

    // The system looks a time zone up as a file, so no dots and no leading slash.
    [GeneratedRegex(@"\A[A-Za-z0-9_+-]+(/[A-Za-z0-9_+-]+)*\z")]
    private static partial Regex TimeZone();

    public static bool IsSlug(string? value) => value is not null && Slug().IsMatch(value);

    public static bool IsHash(string? value) => value is not null && Hash().IsMatch(value);

    /// <summary>Whether it looks like an IANA id; it may still be unknown.</summary>
    public static bool IsTimeZoneId(string value) => value.Length <= MaxTimeZoneLength && TimeZone().IsMatch(value);

    /// <summary>
    /// The panel's own rule (<c>updateUrlValid</c> in the firmware). The URL is sent as a header, where a line
    /// break or a non-ASCII character would make every answer to the panel fail.
    /// </summary>
    public static bool IsUpdateUrl(string value) =>
        value.Length <= MaxUrlLength && value.StartsWith("http://", StringComparison.Ordinal)
        && value.All(c => c is > ' ' and <= '~') && Uri.TryCreate(value, UriKind.Absolute, out _);

    public static bool HasControlCharacters(string value) => value.Any(char.IsControl);

    /// <summary>As <see cref="HasControlCharacters"/>, but line breaks and tabs are fine.</summary>
    public static bool HasControlCharactersInText(string value) =>
        value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));
}
