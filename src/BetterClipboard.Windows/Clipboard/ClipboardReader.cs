using System.Runtime.InteropServices;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Clipboard;

/// <param name="TooLarge">Its text, files or picture did not fit, and nothing else in it is worth keeping.</param>
internal sealed record ClipboardReadResult(IReadOnlyList<ClipFormatData> Formats, bool ExcludedByProducer, bool PlainTextOnly = false, bool TooLarge = false);

/// <summary>Copies the clipboard's content. The clipboard must be open and stays open; other programs cannot copy meanwhile.</summary>
internal static class ClipboardReader
{
    public static ClipboardReadResult Read(CaptureOptions options)
    {
        if (IsExcludedByProducer())
        {
            return new ClipboardReadResult([], ExcludedByProducer: true);
        }

        // Snapshot the enumeration once; order = producer's order of descriptiveness (+ synthesized tail).
        var available = new List<(uint Id, string Name)>();
        bool plainTextOnly = true;
        for (uint id = EnumClipboardFormats(0); id != 0; id = EnumClipboardFormats(id))
        {
            if (id is not (ClipboardFormatRegistry.CF_UNICODETEXT or ClipboardFormatRegistry.CF_TEXT
                or ClipboardFormatRegistry.CF_OEMTEXT or ClipboardFormatRegistry.CF_LOCALE))
            {
                plainTextOnly = false;
            }

            if (ClipboardFormatRegistry.IsHandleFormat(id))
            {
                continue;
            }

            var name = ClipboardFormatRegistry.GetName(id);
            if (name is not null && !ClipFormatNames.IsPrivacyMarker(name))
            {
                available.Add((id, name));
            }
        }

        bool hasUnicode = available.Exists(f => f.Id == ClipboardFormatRegistry.CF_UNICODETEXT);
        bool hasHDrop = available.Exists(f => f.Id == ClipboardFormatRegistry.CF_HDROP);

        // The first bitmap is the program's own, the second one Windows makes from it.
        uint? dibFlavor = available.Where(f => f.Id is ClipboardFormatRegistry.CF_DIB or ClipboardFormatRegistry.CF_DIBV5)
            .Select(f => (uint?)f.Id).FirstOrDefault();

        var chosen = new List<(int Order, ClipFormatData Data)>();
        long budget = options.MaxItemBytes;
        bool leftOut = false;

        // Pass 1: portable formats, in priority order (text first — it is what most pastes use).
        foreach (var (order, format) in Prioritized(available, hasHDrop, dibFlavor, options))
        {
            if (TryCopy(format.Id, format.Name, ref budget, ref leftOut) is { } data)
            {
                chosen.Add((order, data));
            }
        }

        // Pass 2: app-private formats, only when asked and only within the remaining budget.
        if (options.PreserveAllFormats)
        {
            for (int i = 0; i < available.Count; i++)
            {
                var (id, name) = available[i];
                if (chosen.Exists(c => string.Equals(c.Data.Name, name, StringComparison.Ordinal)) ||
                    IsPortable(id, name) ||
                    (hasUnicode && id is ClipboardFormatRegistry.CF_TEXT or ClipboardFormatRegistry.CF_OEMTEXT) ||
                    id is ClipboardFormatRegistry.CF_DIB or ClipboardFormatRegistry.CF_DIBV5 ||
                    id == ClipboardFormatRegistry.CF_LOCALE ||
                    (!options.CaptureImages && ClipFormatNames.IsImage(name)))
                {
                    continue;
                }

                bool ignored = false;
                if (TryCopy(id, name, ref budget, ref ignored) is { } data)
                {
                    chosen.Add((i, data));
                }
            }
        }

        var formats = chosen.OrderBy(c => c.Order).Select(c => c.Data).ToList();
        bool onlyMarkup = !formats.Exists(format => format.Name is ClipFormatNames.UnicodeText or ClipFormatNames.HDrop || ClipFormatNames.IsImage(format.Name));
        bool tooLarge = leftOut && onlyMarkup;

        // With pictures switched off, nothing worth keeping is left of one that was copied in a browser.
        bool picture = onlyMarkup && !options.CaptureImages && available.Exists(format => ClipFormatNames.IsImage(format.Name));
        return new ClipboardReadResult(tooLarge || picture ? [] : formats, ExcludedByProducer: false, plainTextOnly, tooLarge);
    }

    private static bool IsExcludedByProducer()
    {
        if (IsAvailable(ClipFormatNames.ExcludeFromMonitor) || IsAvailable(ClipFormatNames.ViewerIgnore))
        {
            return true;
        }

        uint canInclude = ClipboardFormatRegistry.GetOrRegisterId(ClipFormatNames.CanIncludeInHistory);
        if (canInclude != 0 && IsClipboardFormatAvailable(canInclude))
        {
            // 0 means "do not record". What cannot be read counts as that, too.
            var value = CopyHandle(GetClipboardData(canInclude), 64);
            return value is not { Length: >= 4 } || BitConverter.ToUInt32(value, 0) == 0;
        }

        return false;
    }

    private static IEnumerable<(int Order, (uint Id, string Name) Format)> Prioritized(
        List<(uint Id, string Name)> available, bool hasHDrop, uint? dibFlavor, CaptureOptions options)
    {
        var wanted = new List<string> { ClipFormatNames.UnicodeText };
        if (options.CaptureFiles && hasHDrop)
        {
            wanted.Add(ClipFormatNames.HDrop);
            wanted.Add(ClipFormatNames.PreferredDropEffect);
        }

        wanted.Add(ClipFormatNames.Html);
        wanted.Add(ClipFormatNames.Rtf);
        wanted.Add(ClipFormatNames.UrlW);
        if (options.CaptureImages)
        {
            wanted.Add(ClipFormatNames.Png);
            wanted.Add(ClipFormatNames.PngMime);
            if (dibFlavor is { } flavor)
            {
                wanted.Add(flavor == ClipboardFormatRegistry.CF_DIBV5 ? ClipFormatNames.DibV5 : ClipFormatNames.Dib);
            }
        }

        foreach (var name in wanted)
        {
            int index = available.FindIndex(f => string.Equals(f.Name, name, StringComparison.Ordinal));
            if (index >= 0)
            {
                yield return (index, available[index]);
            }
        }
    }

    private static bool IsPortable(uint id, string name) =>
        id is ClipboardFormatRegistry.CF_UNICODETEXT or ClipboardFormatRegistry.CF_HDROP
        || name is ClipFormatNames.Html or ClipFormatNames.Rtf or ClipFormatNames.UrlW or ClipFormatNames.Png
            or ClipFormatNames.PngMime or ClipFormatNames.PreferredDropEffect;

    /// <returns>Null when there is nothing to copy or it is too large.</returns>
    private static ClipFormatData? TryCopy(uint id, string name, ref long budget, ref bool leftOut)
    {
        // GetClipboardData renders delayed formats synchronously in the producer; 0 means it declined.
        nint handle = GetClipboardData(id);
        if (handle == 0)
        {
            return null;
        }

        leftOut |= (long)GlobalSize(handle) > budget;
        var bytes = CopyHandle(handle, budget);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        if (id == ClipboardFormatRegistry.CF_UNICODETEXT)
        {
            // The memory is often larger than the text, with rubbish after its end. Cut off, so that equal texts have equal bytes.
            bytes = UnicodeTextCodec.Encode(UnicodeTextCodec.Decode(bytes));
        }

        budget -= bytes.Length;
        return new ClipFormatData(name, bytes);
    }

    /// <returns>Null when it is no memory or too large.</returns>
    private static byte[]? CopyHandle(nint handle, long maxBytes)
    {
        if (handle == 0)
        {
            return null;
        }

        // GlobalSize is 0 for non-HGLOBAL handles (e.g. OLE formats exposed via IStream/IStorage).
        long size = (long)GlobalSize(handle);
        if (size <= 0 || size > maxBytes || size > Array.MaxLength)
        {
            return null;
        }

        nint pointer = GlobalLock(handle);
        if (pointer == 0)
        {
            return null;
        }

        try
        {
            var bytes = new byte[size];
            Marshal.Copy(pointer, bytes, 0, (int)size);
            return bytes;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static bool IsAvailable(string name)
    {
        uint id = ClipboardFormatRegistry.GetOrRegisterId(name);
        return id != 0 && IsClipboardFormatAvailable(id);
    }
}
