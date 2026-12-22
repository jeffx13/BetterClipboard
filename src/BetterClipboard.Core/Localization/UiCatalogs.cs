using System.Text.Json;

namespace BetterClipboard.Core.Localization;

/// <summary>
/// The catalogs inside the program, <c>Localization/{tag}.json</c>. "$language" holds the language's names and direction; every other
/// entry is a text. English is the text in the code and needs none.
/// </summary>
internal static class UiCatalogs
{
    private const string Prefix = "BetterClipboard.Core.Localization.";
    private const string Header = "$language";

    public static IReadOnlyList<UiLanguage> All { get; } =
    [
        new UiLanguage(UiText.EnglishTag, "English", "English", isRightToLeft: false, new Dictionary<string, string>()),
        .. typeof(UiCatalogs).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(Read)
            .OrderBy(language => language.EnglishName, StringComparer.Ordinal),
    ];

    private static UiLanguage Read(string resource)
    {
        using var stream = typeof(UiCatalogs).Assembly.GetManifestResourceStream(resource)!;
        using var document = JsonDocument.Parse(stream);
        var header = document.RootElement.GetProperty(Header);
        bool isRightToLeft = header.TryGetProperty("direction", out var direction) && direction.GetString() == "rtl";
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in document.RootElement.EnumerateObject().Where(entry => entry.Name != Header))
        {
            string text = entry.Value.GetString()!;

            // A text without right-to-left letters, such as the separator of a list, would reorder what it joins.
            strings[entry.Name] = isRightToLeft && RightToLeftText.HoldsRightToLeftText(text) ? RightToLeftText.Embed(text) : text;
        }

        string tag = Path.GetFileNameWithoutExtension(resource[Prefix.Length..]);
        return new UiLanguage(tag, header.GetProperty("name").GetString()!, header.GetProperty("englishName").GetString()!, isRightToLeft, strings);
    }
}
