using System.Globalization;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Presentation;

public static class SourceFileText
{
    public static string MenuLabel(SourceFile file, bool onDisk, DateTimeOffset nowUtc)
    {
        if (!onDisk)
        {
            return file.Name + "\n" + UiText.Translate("moved or deleted");
        }

        var parts = Facts(file, width: null, height: null).ToList();
        if (file.ModifiedUtc is { } modified)
        {
            parts.Add(UiText.Format($"modified {RelativeTimeFormatter.Format(modified, nowUtc)}"));
        }

        return parts.Count == 0 ? file.Name : file.Name + "\n" + UiText.JoinLine(" · ", parts);
    }

    public static IReadOnlyList<string> Facts(SourceFile file, int? width, int? height)
    {
        var parts = new List<string>(3);

        // The bytes' format when it was recognized; else the extension, as Explorer would call the file.
        var format = file.Format ?? (file.Extension.Length > 1 ? file.Extension[1..].ToUpperInvariant() : null);
        if (!string.IsNullOrEmpty(format))
        {
            parts.Add(format);
        }

        if (file.SizeBytes is { } size)
        {
            parts.Add(ByteSizeText.Format(size));
        }

        if (width is > 0 && height is > 0)
        {
            parts.Add($"{width} × {height}");
        }

        return parts;
    }
}
