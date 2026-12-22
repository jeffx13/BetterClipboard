using System.Globalization;
using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Presentation;

/// <summary>When something happened: "just now", "5 min ago", "3 h ago", "Yesterday 14:02", "Mon 09:15", "12 Mar", "12 Mar 2025".</summary>
public static class RelativeTimeFormatter
{
    public static string Format(DateTimeOffset timestamp, DateTimeOffset now, TimeZoneInfo? zone = null, CultureInfo? culture = null)
    {
        zone ??= TimeZoneInfo.Local;
        culture = UiText.DateCulture(culture ?? CultureInfo.CurrentUICulture);

        // A time from another computer may lie ahead.
        var age = now - timestamp;
        if (age < TimeSpan.FromSeconds(45))
        {
            return UiText.Translate("just now");
        }

        if (age < TimeSpan.FromHours(1))
        {
            return UiText.Format(culture, $"{Math.Max(1, (int)Math.Round(age.TotalMinutes))} min ago");
        }

        var local = TimeZoneInfo.ConvertTime(timestamp, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        if (local.Date == today)
        {
            return UiText.Format(culture, $"{(int)age.TotalHours} h ago");
        }

        string time = local.ToString("t", culture);
        if (local.Date == today.AddDays(-1))
        {
            return UiText.Format(culture, $"Yesterday {time}");
        }

        // The order of day and month is the language's: "12 Mar", but "3月12日".
        return today - local.Date < TimeSpan.FromDays(7) ? $"{local.ToString("ddd", culture)} {time}"
            : local.ToString(local.Year == today.Year ? UiText.Translate("d MMM") : UiText.Translate("d MMM yyyy"), culture);
    }
}
