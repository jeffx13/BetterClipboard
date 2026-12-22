using BetterClipboard.Core;
using BetterClipboard.Core.Storage;
using Microsoft.Data.Sqlite;

namespace BetterClipboard;

internal sealed class TempDirectory : IDisposable
{
    private readonly List<ClipStore> stores = [];

    public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BetterClipboard.Tests", Guid.NewGuid().ToString("N"))).FullName;

    public string DatabasePath => System.IO.Path.Combine(Path, "history.db");

    public string Folder(params ReadOnlySpan<string> names) => Directory.CreateDirectory(System.IO.Path.Combine([Path, .. names])).FullName;

    public string Write(string name, string text)
    {
        string path = System.IO.Path.Combine(Path, name);
        File.WriteAllText(path, text);
        return path;
    }

    public ClipStore OpenStore(byte[]? key = null)
    {
        stores.ForEach(open => open.Dispose());
        var store = new ClipStore(DatabasePath, key);
        store.Initialize();
        stores.Add(store);
        return store;
    }

    public void Execute(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        connection.Open();
        connection.Run(sql);
    }

    public void Dispose()
    {
        stores.ForEach(store => store.Dispose());
        BusyFile.Read(() =>
        {
            Directory.Delete(Path, recursive: true);
            return true;
        });
    }
}
