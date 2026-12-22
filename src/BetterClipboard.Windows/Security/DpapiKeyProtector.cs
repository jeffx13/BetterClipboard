using System.Security.Cryptography;
using BetterClipboard.Core.Security;

namespace BetterClipboard.Windows.Security;

/// <summary>Classic DPAPI: only this Windows user, logged in with the password, can open the key, and only with the binding to this PC.</summary>
public sealed class DpapiKeyProtector : IKeyProtector
{
    public string Scheme => "dpapi-user";

    public byte[] Protect(byte[] secret, byte[] entropy) =>
        ProtectedData.Protect(secret, entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] blob, byte[] entropy) =>
        ProtectedData.Unprotect(blob, entropy, DataProtectionScope.CurrentUser);
}
