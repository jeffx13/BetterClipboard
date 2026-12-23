using BetterClipboard.Core.Content;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.App.Panel;

/// <summary>One item of the panel's list, with what the list knows about it.</summary>
public sealed class PanelItem
{
    private DateTimeOffset? newerTime;

    internal PanelItem(long id, ListRow row)
    {
        Id = id;
        Outside = row.Item;
        Entry = row.Entry ?? row.Item!.Entry;
        newerTime = row.Time;
    }

    /// <summary>Something the item's view shows has changed.</summary>
    public event Action? Changed;

    /// <summary>The entry's id; negative for an item the history does not hold.</summary>
    public long Id { get; }

    public ClipEntry Entry { get; private set; }

    /// <summary>The other app's item, when the history does not hold it.</summary>
    public OutsideItem? Outside { get; }

    public string DraftKey => Outside?.DraftKey ?? EditDrafts.EntryKey(Entry.Id);

    public ClipKind Kind => Entry.Kind;

    public string? Heading { get; private set; }

    public bool IsSelected { get; private set; }

    /// <summary>One of several items selected together.</summary>
    public bool IsMarked { get; private set; }

    /// <summary>Whether a line parts it from the next item.</summary>
    public bool HasLine { get; private set; }

    /// <summary>The key that pastes it now, while what goes with it is held.</summary>
    public string? Key { get; private set; }

    public string Text => PreviewText.Display(Entry);

    public bool IsText => Kind is ClipKind.Text or ClipKind.RichText or ClipKind.Link;

    /// <summary>Commands, paths and code read better in a font whose letters are equally wide.</summary>
    public bool IsCode => Kind is not (ClipKind.Link or ClipKind.Image)
        && (Outside is TypedCommand || Entry.Origin is ClipOrigin.PowerShell or ClipOrigin.Cmd || Entry.HasRunHistory
            || (Kind != ClipKind.Files && Entry.IsPathText) || (IsText && CodeHeuristics.LooksLikeCode(Entry.Preview)));

    public string Caption => Outside?.Caption(DateTimeOffset.Now) ?? CardCaption.For(Entry, newerTime, DateTimeOffset.Now);

    public string SpokenName => Entry.Title is { } title
        ? $"{title}: {ContentClassifier.ShortPreview(Text)}"
        : ContentClassifier.ShortPreview(Text);

    public string KindName => Kind switch
    {
        ClipKind.Link => UiText.Translate("Link"),
        ClipKind.Color => UiText.Translate("Color"),
        ClipKind.Image => UiText.Translate("Image"),
        ClipKind.Files => UiText.Translate("Files"),
        _ => UiText.Translate("Text"),
    };

    internal void Update(ListRow row)
    {
        Entry = row.Entry ?? row.Item!.Entry;
        newerTime = row.Time ?? newerTime;
        Changed?.Invoke();
    }

    internal void Refresh() => Changed?.Invoke();

    internal void Set(string? heading, bool selected, bool marked, bool line, string? key)
    {
        if (Heading != heading || IsSelected != selected || IsMarked != marked || HasLine != line || Key != key)
        {
            (Heading, IsSelected, IsMarked, HasLine, Key) = (heading, selected, marked, line, key);
            Changed?.Invoke();
        }
    }
}
