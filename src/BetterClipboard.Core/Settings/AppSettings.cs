using System.Text.Json.Serialization;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Settings;

[JsonConverter(typeof(JsonStringEnumConverter<FlyoutPlacement>))]
public enum FlyoutPlacement
{
    NearCaret,
    NearCursor,
    CenterScreen,
}

[JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>The middle of a window in physical pixels, and its size in effective ones: so both stay right with another scaling.</summary>
public sealed record WindowPlace(int CenterX, int CenterY, double Width, double Height);

/// <summary>What settings.json holds. Read it through <see cref="SettingsStore"/>, which repairs values edited by hand.</summary>
public sealed record AppSettings
{
    public const string DefaultHotkey = "Win+V";
    public const int MaxOpenHotkeys = 8;
    public const int MinFlyoutWidth = 340;
    public const int MinFlyoutHeight = 320;
    public const int MaxFlyoutSize = 8192;
    public const int MaxLinesPerCard = 40;
    public const double MinTextScale = 0.5;
    public const double MaxTextScale = 3;

    // Opening and look
    public string OpenHotkey { get; init; } = DefaultHotkey;
    public IReadOnlyList<string> ExtraOpenHotkeys { get; init; } = [];
    public FlyoutPlacement Placement { get; init; } = FlyoutPlacement.NearCaret;
    public bool CenterOnMainScreen { get; init; }
    public AppTheme Theme { get; init; } = AppTheme.System;
    public string InterfaceLanguage { get; init; } = "system";
    public int LinesPerCard { get; init; } = 4;

    /// <summary>The font of code and commands; null for the usual one.</summary>
    public string? CodeFont { get; init; }

    public bool PeekPicturesOnHover { get; init; } = true;
    public bool AlwaysOpenInAll { get; init; }
    public bool PinnedOnTop { get; init; } = true;

    /// <summary>The panel takes keys while the other app keeps the keyboard, as Windows' own panel does.</summary>
    public bool LeaveFocusInApp { get; init; } = true;

    public IReadOnlyDictionary<string, IReadOnlyList<string>> PanelShortcuts { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    // Pasting
    public bool PasteOnSelect { get; init; } = true;
    public bool MoveToTopOnPaste { get; init; } = true;

    // Recording
    public bool IsCapturePaused { get; init; }
    public bool CaptureImages { get; init; } = true;
    public bool CaptureFiles { get; init; } = true;
    public bool SearchPictureText { get; init; } = true;
    public bool TrimCopiedText { get; init; } = true;
    public bool PreserveAllFormats { get; init; }
    public IReadOnlyList<string> IgnoredApps { get; init; } = [];

    /// <summary>Password managers added to <see cref="IgnoredApps"/> once, so that one the user removed stays removed.</summary>
    public IReadOnlyList<string> SeededIgnoredApps { get; init; } = [];

    /// <summary>How long items stay after their last use; 0 for ever.</summary>
    public int RetentionDays { get; init; }

    /// <summary>The room for items that are neither pinned nor grouped; 0 for no limit.</summary>
    public int MaxTotalSizeMB { get; init; } = 16_384;

    // Other sources
    public bool ImportWindowsHistoryOnStartup { get; init; } = true;
    public bool ImportWindowsScreenshots { get; init; } = true;
    public bool ImportShareXScreenshots { get; init; } = true;
    public bool ShowEverythingTab { get; init; } = true;
    public bool RecordRunHistory { get; init; } = true;
    public bool ShowPowerShellTab { get; init; } = true;
    public bool ShowCmdTab { get; init; } = true;
    public bool KeepClaudeCodePrompts { get; init; } = true;
    public bool KeepCodexPrompts { get; init; } = true;
    public bool KeepNotepadPlusPlusTabs { get; init; } = true;
    public bool RecordNotepadPlusPlusFiles { get; init; } = true;
    public bool EnableCommandLine { get; init; }

    // What the panel remembers
    public bool KeepPanelOpen { get; init; }
    public int FlyoutWidth { get; init; } = 400;
    public int FlyoutHeight { get; init; } = 560;
    public string LastTab { get; init; } = nameof(ClipFilter.All);
    public IReadOnlyList<string> TabOrder { get; init; } = [];
    public IReadOnlyList<string> HiddenTabs { get; init; } = [];
    public bool SearchMatchCase { get; init; }
    public bool SearchWholeWord { get; init; }
    public bool SearchUseRegex { get; init; }
    public bool SearchFuzzy { get; init; }
    public bool SearchPinyin { get; init; } = true;
    public double TextViewerTextSize { get; init; } = 1;
    public bool TextViewerWrap { get; init; } = true;

    /// <summary>Where the Settings window was; null before it was open.</summary>
    public WindowPlace? SettingsPlace { get; init; }

    [JsonIgnore]
    public IReadOnlyList<string> OpenHotkeys => [OpenHotkey, .. ExtraOpenHotkeys];

    public AppSettings WithOpenHotkeys(IReadOnlyList<string> hotkeys) =>
        this with { OpenHotkey = hotkeys.FirstOrDefault() ?? DefaultHotkey, ExtraOpenHotkeys = [.. hotkeys.Skip(1)] };

    /// <summary>The tab a stored name means; All for an unknown one.</summary>
    public static ClipFilter ParseTab(string? name) =>
        Enum.TryParse(name?.Trim(), ignoreCase: true, out ClipFilter filter) && Enum.IsDefined(filter) ? filter : ClipFilter.All;

    /// <summary>These settings with every value in its range and every list without blanks and doubles.</summary>
    public AppSettings Normalize()
    {
        var hotkeys = Clean([OpenHotkey, .. ExtraOpenHotkeys ?? []])
            .DistinctBy(text => string.Concat(text.Where(c => !char.IsWhiteSpace(c))), StringComparer.OrdinalIgnoreCase)
            .Take(MaxOpenHotkeys);
        var (ignored, seeded) = KnownPasswordManagers.Seed(Clean(IgnoredApps), Clean(SeededIgnoredApps));
        return WithOpenHotkeys([.. hotkeys]) with
        {
            Placement = Enum.IsDefined(Placement) ? Placement : FlyoutPlacement.NearCaret,
            Theme = Enum.IsDefined(Theme) ? Theme : AppTheme.System,
            LinesPerCard = Math.Clamp(LinesPerCard, 1, MaxLinesPerCard),
            CodeFont = string.IsNullOrWhiteSpace(CodeFont) ? null : CodeFont.Trim(),
            PanelShortcuts = Input.PanelShortcuts.Normalize(PanelShortcuts),
            IgnoredApps = ignored,
            SeededIgnoredApps = seeded,
            RetentionDays = Math.Clamp(RetentionDays, 0, 36_500),
            MaxTotalSizeMB = Math.Clamp(MaxTotalSizeMB, 0, 1_048_576),
            FlyoutWidth = Math.Clamp(FlyoutWidth, MinFlyoutWidth, MaxFlyoutSize),
            FlyoutHeight = Math.Clamp(FlyoutHeight, MinFlyoutHeight, MaxFlyoutSize),
            LastTab = ParseTab(LastTab).ToString(),
            TabOrder = Tabs(TabOrder),
            HiddenTabs = Tabs(HiddenTabs),
            TextViewerTextSize = double.IsFinite(TextViewerTextSize) ? Math.Clamp(TextViewerTextSize, MinTextScale, MaxTextScale) : 1,
        };
    }

    private static string[] Clean(IReadOnlyList<string?>? texts) =>
        [.. (texts ?? []).Select(text => text?.Trim() ?? string.Empty).Where(text => text.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static string[] Tabs(IReadOnlyList<string>? names) =>
        [.. (names ?? []).Select(ParseTab).Where(tab => tab != ClipFilter.All).Distinct().Select(tab => tab.ToString())];
}
