using System.Security.Cryptography;
using System.Text;

namespace BetterClipboard.Core.Security;

/// <summary>
/// Binds the history to this PC and Windows account. The secret is stored nowhere: every start derives it again, and the sealed key
/// opens only with it.
/// </summary>
public static class MachineBinding
{
    /// <summary>Length of the derived binding in bytes (256 bits).</summary>
    public const int Length = 32;

    /// <summary>Changing it orphans every history.</summary>
    private const string Salt = "BetterClipboard/MachineBinding/v1";

    /// <summary>Chosen once; changing it orphans every history.</summary>
    private static readonly Guid StoreNamespace = new("5b1f0e6c-4c1d-4f58-9a8e-2f3d9c7b6a41");

    public static byte[] Derive(string machineGuid, string userSid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineGuid);
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);
        if (!Guid.TryParse(machineGuid.Trim(), out var guid))
        {
            throw new ArgumentException($"MachineGuid '{machineGuid}' is not a GUID.", nameof(machineGuid));
        }

        // Normalizing through Guid makes "{ABC…}" and "abc…" derive the same binding.
        var ikm = Encoding.UTF8.GetBytes("machine:" + guid.ToString("D"));
        var salt = Encoding.UTF8.GetBytes(Salt);
        var info = Encoding.UTF8.GetBytes("user:" + userSid.Trim().ToUpperInvariant());
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, Length, salt, info);
    }

    public static Guid StoreId(ReadOnlySpan<byte> binding)
    {
        if (binding.Length != Length)
        {
            throw new ArgumentException($"Binding must be {Length} bytes.", nameof(binding));
        }

        // Hash the binding first so the UUID input is not the secret itself.
        return Uuid.V5(StoreNamespace, "store:" + Convert.ToHexStringLower(SHA256.HashData(binding)));
    }
}
