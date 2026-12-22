using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Security;

/// <summary>Keeps the key of the history file beside it, sealed so that only this Windows user on this PC can open it.</summary>
public sealed class HistoryKeyVault(string keyFilePath, IKeyProtector protector, byte[] binding)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public bool Exists => File.Exists(keyFilePath);

    public byte[] GetOrCreateKey()
    {
        if (Exists)
        {
            return LoadKey();
        }

        var key = RandomNumberGenerator.GetBytes(ClipStore.KeyLength);
        var file = new KeyFile(1, protector.Scheme, "sqlite3mc-chacha20", DateTimeOffset.UtcNow, Convert.ToBase64String(protector.Protect(key, binding)));
        string part = keyFilePath + ".tmp";
        File.WriteAllText(part, JsonSerializer.Serialize(file, JsonOptions));
        File.Move(part, keyFilePath, overwrite: false);
        return key;
    }

    private byte[] LoadKey()
    {
        string text = BusyFile.Read(() => File.ReadAllText(keyFilePath));
        try
        {
            if (JsonSerializer.Deserialize<KeyFile>(text) is { Version: 1, WrappedKey: { } wrapped } file && file.Protection == protector.Scheme
                && protector.Unprotect(Convert.FromBase64String(wrapped), binding) is { Length: ClipStore.KeyLength } key)
            {
                return key;
            }
        }
        catch (Exception ex) when (ex is JsonException or CryptographicException or FormatException)
        {
            throw new HistoryUnreadableException($"The key of the history cannot be opened on this PC for this user ({keyFilePath}).", ex);
        }

        throw new HistoryUnreadableException($"The key file of the history has an unknown form ({keyFilePath}).");
    }

    private sealed record KeyFile(
        [property: JsonPropertyName("version")] int Version,
        [property: JsonPropertyName("protection")] string Protection,
        [property: JsonPropertyName("cipher")] string Cipher,
        [property: JsonPropertyName("createdUtc")] DateTimeOffset CreatedUtc,
        [property: JsonPropertyName("wrappedKey")] string? WrappedKey);
}
