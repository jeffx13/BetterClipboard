using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace BetterClipboard.Core.Localization;

/// <summary>One language of the interface, read from its catalog.</summary>
/// <param name="tag">The catalog's file name, a culture's name such as "es" or "zh-Hans".</param>
/// <param name="name">Its name in the language itself.</param>
public sealed class UiLanguage(string tag, string name, string englishName, bool isRightToLeft, IReadOnlyDictionary<string, string> strings)
{
    public string Tag { get; } = tag;

    public string Name { get; } = name;

    public string EnglishName { get; } = englishName;

    public bool IsRightToLeft { get; } = isRightToLeft;

    public CultureInfo Culture { get; } = CultureInfo.GetCultureInfo(tag);

    /// <summary>The names Windows knows the language by, the most exact one first: "es-ES", "es".</summary>
    public IReadOnlyList<string> WindowsLanguageNames => [.. new[] { CultureInfo.CreateSpecificCulture(Tag).Name, Tag }.Distinct()];

    internal IReadOnlyDictionary<string, string> Strings { get; } = strings;

    public bool TryGet(string key, [NotNullWhen(true)] out string? text) => Strings.TryGetValue(key, out text);

    public override string ToString() => Tag;
}
