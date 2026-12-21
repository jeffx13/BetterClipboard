using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;

namespace BetterClipboard.Core.Presentation;

public static class DeleteListed
{
    public static IReadOnlyList<long> Select(IEnumerable<ClipEntry> listed) =>
        listed.Where(entry => !entry.IsPinned).Select(entry => entry.Id).Distinct().ToList();

    public static string Summary(ListedDeletion result)
    {
        if (result.Deleted == 0)
        {
            return UiText.Translate("Nothing to delete: every listed card is pinned");
        }

        int deleted = result.Deleted;
        var parts = new List<string> { UiText.Plural(deleted, $"Deleted {deleted:N0} card", $"Deleted {deleted:N0} cards") };
        if (result.Recycled > 0)
        {
            int moved = result.Recycled;
            parts.Add(UiText.Plural(moved, $"{moved:N0} screenshot moved to the Recycle Bin", $"{moved:N0} screenshots moved to the Recycle Bin"));
        }

        if (result.RecycleFailed > 0)
        {
            int failed = result.RecycleFailed;
            parts.Add(UiText.Plural(failed, $"{failed:N0} screenshot file could not be moved", $"{failed:N0} screenshot files could not be moved"));
        }

        return string.Join(UiText.Translate(", "), parts);
    }

    public static string RecycleFailure(int failed) =>
        UiText.Plural(failed, $"{failed:N0} screenshot file could not be moved to the Recycle Bin", $"{failed:N0} screenshot files could not be moved to the Recycle Bin");

    public static string ClearNote(int files) => files <= 0
        ? string.Empty
        : UiText.Plural(files, $"{files:N0} screenshot file moves to the Recycle Bin.", $"{files:N0} screenshot files move to the Recycle Bin.");
}
