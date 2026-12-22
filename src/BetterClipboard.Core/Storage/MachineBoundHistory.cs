using System.Globalization;
using System.Security.Cryptography;
using BetterClipboard.Core.Security;

namespace BetterClipboard.Core.Storage;

/// <param name="SetAside">Where a history that cannot be read here was moved to.</param>
/// <param name="Reason">Why it cannot be read.</param>
public sealed record MachineBoundHistoryResult(ClipStore Store, string StoreDirectory, bool CreatedKey, string? SetAside = null, string? Reason = null);

/// <summary>
/// Opens the history of this Windows user on this PC. Each PC and user has a folder of its own, so a data folder that is
/// copied or synced to another PC starts a new history there and leaves the first one alone.
/// </summary>
public static class MachineBoundHistory
{
    public const string DatabaseFileName = "history.db";
    public const string KeyFileName = "history.key";

    public static MachineBoundHistoryResult Open(AppPaths paths, IKeyProtector protector, byte[] binding, DateTimeOffset now)
    {
        string folder = paths.StoreDirectory(MachineBinding.StoreId(binding));
        try
        {
            return OpenStore(folder, protector, binding);
        }
        catch (HistoryUnreadableException ex)
        {
            // Never deleted: the user may still have the Windows profile the key belongs to.
            string aside = FreeName($"{folder}.unreadable-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}");
            Directory.Move(folder, aside);
            return OpenStore(folder, protector, binding) with { SetAside = aside, Reason = ex.Message };
        }
    }

    private static MachineBoundHistoryResult OpenStore(string folder, IKeyProtector protector, byte[] binding)
    {
        Directory.CreateDirectory(folder);
        var vault = new HistoryKeyVault(Path.Combine(folder, KeyFileName), protector, binding);
        bool createdKey = !vault.Exists;
        byte[] key = vault.GetOrCreateKey();
        try
        {
            var store = new ClipStore(Path.Combine(folder, DatabaseFileName), key);
            store.Initialize();
            return new MachineBoundHistoryResult(store, folder, createdKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static string FreeName(string wanted)
    {
        string name = wanted;
        for (int i = 2; Path.Exists(name); i++)
        {
            name = $"{wanted}-{i}";
        }

        return name;
    }
}
