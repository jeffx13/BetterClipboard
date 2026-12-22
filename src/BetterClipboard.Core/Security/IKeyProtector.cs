namespace BetterClipboard.Core.Security;

/// <summary>DPAPI, or a fake in tests.</summary>
public interface IKeyProtector
{
    /// <summary>Short identifier persisted with sealed blobs (e.g. <c>dpapi-user</c>) so future protectors can coexist.</summary>
    string Scheme { get; }

    byte[] Protect(byte[] secret, byte[] entropy);

    byte[] Unprotect(byte[] blob, byte[] entropy);
}
