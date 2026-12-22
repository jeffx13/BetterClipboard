using System.Collections.Concurrent;
using BetterClipboard.Core.Model;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Clipboard;

/// <summary>The names formats are stored by. Those only the program that set them can read are never kept.</summary>
internal static class ClipboardFormatRegistry
{
    /// <summary>For tests: every window station has numbers of its own for the registered formats.</summary>
    internal static void Forget()
    {
        RegisteredNames.Clear();
        RegisteredIds.Clear();
    }

    internal const uint CF_TEXT = 1;
    private const uint CF_BITMAP = 2;
    private const uint CF_METAFILEPICT = 3;
    internal const uint CF_OEMTEXT = 7;
    internal const uint CF_DIB = 8;
    private const uint CF_PALETTE = 9;
    internal const uint CF_UNICODETEXT = 13;
    private const uint CF_ENHMETAFILE = 14;
    internal const uint CF_HDROP = 15;
    internal const uint CF_LOCALE = 16;
    internal const uint CF_DIBV5 = 17;

    private static readonly Dictionary<uint, string> StandardNames = new()
    {
        [1] = "CF_TEXT", [2] = "CF_BITMAP", [3] = "CF_METAFILEPICT", [4] = "CF_SYLK", [5] = "CF_DIF",
        [6] = "CF_TIFF", [7] = "CF_OEMTEXT", [8] = ClipFormatNames.Dib, [9] = "CF_PALETTE", [10] = "CF_PENDATA",
        [11] = "CF_RIFF", [12] = "CF_WAVE", [13] = ClipFormatNames.UnicodeText, [14] = "CF_ENHMETAFILE",
        [15] = ClipFormatNames.HDrop, [16] = ClipFormatNames.Locale, [17] = ClipFormatNames.DibV5,
    };

    private static readonly Dictionary<string, uint> StandardIds =
        StandardNames.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

    private static readonly ConcurrentDictionary<uint, string> RegisteredNames = new();
    private static readonly ConcurrentDictionary<string, uint> RegisteredIds = new(StringComparer.Ordinal);

    /// <returns>Null for a format that is never kept.</returns>
    public static string? GetName(uint id)
    {
        if (StandardNames.TryGetValue(id, out var standard))
        {
            return standard;
        }

        if (id < 0xC000)
        {
            // 0x0080–0x008E display formats, 0x0200–0x03FF private/GDI ranges: owner-specific, not portable.
            return null;
        }

        if (RegisteredNames.TryGetValue(id, out var cached))
        {
            return cached;
        }

        // Registered format names are atoms, limited to 255 chars.
        Span<char> buffer = stackalloc char[256];
        int length;
        unsafe
        {
            fixed (char* pointer = buffer)
            {
                length = GetClipboardFormatName(id, pointer, buffer.Length);
            }
        }

        if (length <= 0)
        {
            return null;
        }

        var name = new string(buffer[..length]);
        RegisteredNames[id] = name;
        RegisteredIds[name] = id;
        return name;
    }

    public static uint GetOrRegisterId(string name)
    {
        if (StandardIds.TryGetValue(name, out var standard))
        {
            return standard;
        }

        if (RegisteredIds.TryGetValue(name, out var cached))
        {
            return cached;
        }

        uint id = RegisterClipboardFormat(name);
        if (id != 0)
        {
            RegisteredIds[name] = id;
            RegisteredNames[id] = name;
        }

        return id;
    }

    /// <summary>Handles instead of bytes. Windows makes them from a format that is kept.</summary>
    public static bool IsHandleFormat(uint id) =>
        id is CF_BITMAP or CF_METAFILEPICT or CF_PALETTE or CF_ENHMETAFILE or 0x0080 or 0x0082 or 0x0083 or 0x008E
        || id is >= 0x0300 and <= 0x03FF;
}
