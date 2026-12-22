namespace BetterClipboard.Core.Model;

/// <summary>Formats are stored by name: the numbers of registered formats change with every Windows session.</summary>
public static class ClipFormatNames
{
    /// <summary>UTF-16LE, NUL-terminated text (<c>CF_UNICODETEXT</c> = 13). The canonical text format.</summary>
    public const string UnicodeText = "CF_UNICODETEXT";

    /// <summary>Device-independent bitmap with a <c>BITMAPINFOHEADER</c> (<c>CF_DIB</c> = 8).</summary>
    public const string Dib = "CF_DIB";

    /// <summary>Device-independent bitmap with a <c>BITMAPV5HEADER</c> — keeps alpha/color space (<c>CF_DIBV5</c> = 17).</summary>
    public const string DibV5 = "CF_DIBV5";

    /// <summary>File-drop list, a <c>DROPFILES</c> struct followed by paths (<c>CF_HDROP</c> = 15).</summary>
    public const string HDrop = "CF_HDROP";

    /// <summary>Input locale (LCID DWORD) associated with <c>CF_TEXT</c> conversions (<c>CF_LOCALE</c> = 16).</summary>
    public const string Locale = "CF_LOCALE";

    /// <summary>UTF-8 "CF_HTML" payload with the <c>Version:/StartHTML:</c> header (registered format).</summary>
    public const string Html = "HTML Format";

    /// <summary>RTF document bytes (registered format).</summary>
    public const string Rtf = "Rich Text Format";

    /// <summary>PNG bytes as published by browsers, Office and the Snipping Tool (registered format).</summary>
    public const string Png = "PNG";

    /// <summary>PNG bytes under the MIME-style name some apps (e.g. Firefox) use (registered format).</summary>
    public const string PngMime = "image/png";

    /// <summary>DROPEFFECT: 1 copied, 2 cut.</summary>
    public const string PreferredDropEffect = "Preferred DropEffect";

    /// <summary>UTF-16 URL accompanying text copied from browsers' address bars (registered format).</summary>
    public const string UrlW = "UniformResourceLocatorW";

    /// <summary>Password managers set it.</summary>
    public const string ExcludeFromMonitor = "ExcludeClipboardContentFromMonitorProcessing";

    /// <summary>Documented DWORD marker: 0 = exclude from clipboard history, 1 = explicitly include.</summary>
    public const string CanIncludeInHistory = "CanIncludeInClipboardHistory";

    /// <summary>For cloud sync only: it says nothing about a history on this PC.</summary>
    public const string CanUploadToCloud = "CanUploadToCloudClipboard";

    /// <summary>An older convention, still used by KeePass and others.</summary>
    public const string ViewerIgnore = "Clipboard Viewer Ignore";

    public static bool IsImage(string name) => name is Dib or DibV5 or Png or PngMime;

    public static bool IsPrivacyMarker(string name) =>
        name is ExcludeFromMonitor or CanIncludeInHistory or CanUploadToCloud or ViewerIgnore;
}
