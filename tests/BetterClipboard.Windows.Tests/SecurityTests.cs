using System.Security.Cryptography;
using BetterClipboard.Core;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Security;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Security;

namespace BetterClipboard.Windows.Tests;

public sealed class SecurityTests : IDisposable
{
    private readonly TempDirectory temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void MachineIdentity_IsReadableStableAndRedacted()
    {
        var identity = MachineIdentity.Current();
        Assert.True(Guid.TryParse(identity.MachineGuid, out _));
        Assert.StartsWith("S-1-", identity.UserSid, StringComparison.Ordinal);
        Assert.Equal(identity, MachineIdentity.Current());
        Assert.DoesNotContain(identity.MachineGuid, identity.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(identity.UserSid, identity.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Dpapi_RequiresTheSameBinding()
    {
        var protector = new DpapiKeyProtector();
        var secret = RandomNumberGenerator.GetBytes(32);
        var binding = CurrentBinding();
        var blob = protector.Protect(secret, binding);

        Assert.Equal(secret, protector.Unprotect(blob, binding));
        var otherMachine = MachineBinding.Derive(Guid.NewGuid().ToString(), MachineIdentity.Current().UserSid);
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(blob, otherMachine));
    }

    [Fact]
    public void MachineBoundStore_WithRealDpapi_Persists()
    {
        var paths = new AppPaths(temp.Path);
        var binding = CurrentBinding();
        var first = MachineBoundHistory.Open(paths, new DpapiKeyProtector(), binding, DateTimeOffset.Now);
        var capture = new ClipCapture
        {
            Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("sealed by dpapi"))],
            CapturedAtUtc = DateTimeOffset.Now,
        };
        first.Store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true);
        first.Store.Dispose();

        var second = MachineBoundHistory.Open(paths, new DpapiKeyProtector(), binding, DateTimeOffset.Now);
        Assert.False(second.CreatedKey);
        Assert.Null(second.SetAside);
        Assert.Equal("sealed by dpapi", second.Store.Query(new ClipQuery()).Single().Preview);
        Assert.Contains("\"protection\": \"dpapi-user\"", File.ReadAllText(Path.Combine(second.StoreDirectory, MachineBoundHistory.KeyFileName)), StringComparison.Ordinal);
        second.Store.Dispose();
    }

    private static byte[] CurrentBinding()
    {
        var identity = MachineIdentity.Current();
        return MachineBinding.Derive(identity.MachineGuid, identity.UserSid);
    }
}
