using BetterClipboard.Core.Model;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Imaging;
using BetterClipboard.Windows.Integrations;
using BetterClipboard.Windows.Shell;

namespace BetterClipboard.Windows.Tests;

public sealed class FileOnDiskTests : IDisposable
{
    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Check_AsksLocalDrivesOnly()
    {
        var path = Path.Combine(temp.Path, "BC-TEST shot.png");
        File.WriteAllBytes(path, [1]);
        Assert.Equal(FilePresence.OnDisk, FileOnDisk.Check(path));
        File.Delete(path);
        Assert.Equal(FilePresence.Missing, FileOnDisk.Check(path));
        Assert.Equal(FilePresence.OnDisk, FileOnDisk.Check(temp.Path));

        Assert.Equal(FilePresence.Missing, FileOnDisk.Check(null));
        Assert.Equal(FilePresence.Missing, FileOnDisk.Check("   "));
        Assert.Equal(FilePresence.Missing, FileOnDisk.Check(@"relative\shot.png"));
        Assert.Equal(FilePresence.Unknown, FileOnDisk.Check(@"\\bc-test-no-such-server\share\shot.png"));

        // A letter no drive uses (the tests never run with every letter mapped).
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        char free = Enumerable.Range('D', 23).Select(c => (char)c).First(c => !used.Contains(c));
        Assert.Equal(FilePresence.Missing, FileOnDisk.Check($@"{free}:\BC-TEST\shot.png"));
    }
}
