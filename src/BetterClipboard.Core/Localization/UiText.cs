using System.Globalization;

namespace BetterClipboard.Core.Localization;

/// <summary>
/// The interface texts in the chosen language. The English text is the key; the catalogs (<c>Localization/*.json</c>) are edited with
/// <c>dev/catalog.py</c>.
/// </summary>
public static class UiText
{
    /// <summary>The setting that follows Windows' display language.</summary>
    public const string SystemSelection = "system";

    public const string EnglishTag = "en";

    private static volatile Resolved? resolved;

    /// <summary>The setting: <see cref="SystemSelection"/> or a language's tag.</summary>
    public static string Language { get; set; } = SystemSelection;

    /// <summary>English first, then the others by their English names.</summary>
    public static IReadOnlyList<UiLanguage> Languages => UiCatalogs.All;

    public static UiLanguage English => Languages[0];

    public static UiLanguage Current
    {
        get
        {
            string selection = Language;
            var windows = CultureInfo.CurrentUICulture;
            var last = resolved;
            if (last is null || last.Selection != selection || !ReferenceEquals(last.Windows, windows))
            {
                resolved = last = new Resolved(selection, windows, Resolve(selection, windows));
            }

            return last.Language;
        }
    }

    /// <summary>The chosen language; else the one of Windows, such as zh-Hans for a Windows in zh-SG; else English.</summary>
    public static UiLanguage Resolve(string? selection, CultureInfo windows)
    {
        var chosen = Find(selection);
        for (var culture = windows; chosen is null && culture.Name.Length > 0; culture = culture.Parent)
        {
            chosen = Find(culture.Name);
        }

        return chosen ?? English;

        static UiLanguage? Find(string? tag) => Languages.FirstOrDefault(l => string.Equals(l.Tag, tag, StringComparison.OrdinalIgnoreCase));
    }

    public static string Translate(string english) => Translate(english, Current);

    public static string Translate(string english, UiLanguage language) => language.TryGet(english, out string? text) ? text : english;

    /// <summary>Translates a text with values in it: <c>Format($"Add to {name}")</c> has the key "Add to {0}".</summary>
    public static string Format(FormattableString message) => Format(CultureInfo.CurrentCulture, message);

    public static string Format(IFormatProvider? provider, FormattableString message) =>
        RightToLeftText.Finish(string.Format(provider, Translate(message.Format), message.GetArguments()));

    /// <summary>
    /// Translates a text that depends on a number: <c>Plural(n, $"{n:N0} item", $"{n:N0} items")</c>. Both texts must hold the same
    /// values in the same order.
    /// </summary>
    public static string Plural(long count, FormattableString one, FormattableString other) => Plural(CultureInfo.CurrentCulture, count, one, other);

    public static string Plural(IFormatProvider? provider, long count, FormattableString one, FormattableString other)
    {
        string? text = null;
        if (Current != English)
        {
            Current.TryGet(PluralKey(other.Format, PluralForm(Current.Tag, count)), out text);
        }

        return RightToLeftText.Finish(string.Format(provider, text ?? (PluralForm(EnglishTag, count) == "one" ? one : other).Format, other.GetArguments()));
    }

    /// <summary>A number with its unit, such as "23.7 KB" or "1280 × 720": a right-to-left line would turn it around.</summary>
    public static string Measure(string text) => Current.IsRightToLeft ? RightToLeftText.KeepLeftToRight(text) : text;

    /// <summary>Joins the parts of one line, in the order the language reads.</summary>
    public static string JoinLine(string separator, IEnumerable<string> parts)
    {
        string line = string.Join(separator, parts);
        return Current.IsRightToLeft && line.Length > 0 ? RightToLeftText.Embed(line) : line;
    }

    /// <summary>
    /// The culture for dates in a text: the user's own regional format when it speaks the interface's language, else the language's,
    /// so that no line mixes two languages.
    /// </summary>
    public static CultureInfo DateCulture(CultureInfo regional)
    {
        var language = Current;
        for (var culture = regional; culture.Name.Length > 0; culture = culture.Parent)
        {
            if (culture.Name == language.Tag)
            {
                return regional;
            }
        }

        // The invariant culture writes English.
        return regional.Name.Length == 0 && language == English ? regional : language.Culture;
    }

    /// <summary>The catalogs' key of one form of a text that depends on a number.</summary>
    private static string PluralKey(string other, string form) => $"{other}#{form}";

    /// <summary>The form a language uses with a number, by the rules of Unicode CLDR.</summary>
    internal static string PluralForm(string tag, long count)
    {
        long n = Math.Abs(count);
        return tag switch
        {
            "zh-Hans" => "other",
            "ru" when n % 10 == 1 && n % 100 != 11 => "one",
            "ru" when n % 10 is 2 or 3 or 4 && n % 100 is not (12 or 13 or 14) => "few",
            "ru" => "other",
            _ => n == 1 ? "one" : "other",
        };
    }

    private sealed record Resolved(string Selection, CultureInfo Windows, UiLanguage Language);
}
