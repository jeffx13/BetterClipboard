using BetterClipboard.Core.Input;
using BetterClipboard.Core.Settings;

namespace BetterClipboard.Windows.Input;

/// <summary>The shortcuts that open the panel, as the settings hold them.</summary>
public static class HotkeyList
{
    /// <summary>The usable ones, each once and no more than the app registers.</summary>
    public static IReadOnlyList<HotkeyGesture> Parse(IEnumerable<string?> texts)
    {
        var gestures = new List<HotkeyGesture>();
        foreach (var text in texts)
        {
            if (gestures.Count < AppSettings.MaxOpenHotkeys && HotkeyGesture.TryParse(text, out var gesture) && !gestures.Contains(gesture))
            {
                gestures.Add(gesture);
            }
        }

        return gestures;
    }
}
