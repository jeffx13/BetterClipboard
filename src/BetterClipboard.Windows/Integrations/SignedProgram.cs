using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Windows.Clipboard;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Whether the program behind a window is the real one, by its name and signature: another could take the name, read what is
/// searched and answer with made-up files.
/// </summary>
public sealed class SignedProgram
{
    /// <summary>For each version of a file, because the check takes tens of milliseconds.</summary>
    private static readonly ConcurrentDictionary<(string Path, long Length, DateTime Written), string?> Signers = [];

    private readonly Func<string, bool> hasItsName;
    private readonly string[] signers;

    private SignedProgram(Func<string, bool> hasItsName, params string[] signers)
    {
        this.hasItsName = hasItsName;
        this.signers = signers;
    }

    public static SignedProgram Everything { get; } = new(
        name => name.StartsWith("Everything", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase),
        "voidtools", "voidtools PTY LTD");

    public static SignedProgram NotepadPlusPlus { get; } = new(
        name => name.Equals(NotepadPlusPlusSources.ExecutableName, StringComparison.OrdinalIgnoreCase),
        "NOTEPAD++");

    public ProgramCheck CheckProcess(uint processId) =>
        SourceAppResolver.TryGetImagePath(processId) is { } path ? CheckFile(path) : new(null, "Windows does not tell its program");

    public ProgramCheck CheckFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string name = Path.GetFileName(path);
        if (!hasItsName(name))
        {
            return new(path, $"its program is {name}");
        }

        try
        {
            var file = new FileInfo(path);
            string? signer = Signers.GetOrAdd((path, file.Length, file.LastWriteTimeUtc), static key => SignerOf(key.Path));
            return new(path, signer is null ? "its program has no valid signature"
                : signers.Contains(signer, StringComparer.OrdinalIgnoreCase) ? null
                : $"its program is signed by {signer}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return new(path, "its program could not be read");
        }
    }

    /// <returns>The organization; null without a valid signature.</returns>
    private static string? SignerOf(string path)
    {
        if (!HasValidSignature(path))
        {
            return null;
        }

#pragma warning disable SYSLIB0057 // Nothing newer reads who signed a program; the signature itself is checked above.
        using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        return signer.SubjectName.EnumerateRelativeDistinguishedNames()
            .FirstOrDefault(part => !part.HasMultipleElements && part.GetSingleElementType().Value == "2.5.4.10")?.GetSingleElementValue()
            ?? "nobody it names";
    }

    private static unsafe bool HasValidSignature(string path)
    {
        fixed (char* name = path)
        {
            var file = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = (nint)name };
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WTD_UI_NONE,
                fdwRevocationChecks = WTD_REVOKE_NONE,
                dwUnionChoice = WTD_CHOICE_FILE,
                pFile = (nint)(&file),
                dwStateAction = WTD_STATEACTION_IGNORE,
                dwProvFlags = WTD_CACHE_ONLY_URL_RETRIEVAL,
            };
            return WinVerifyTrust(0, WINTRUST_ACTION_GENERIC_VERIFY_V2, ref data) == 0;
        }
    }
}

/// <param name="ExecutablePath">Null when Windows does not tell it.</param>
/// <param name="Problem">Why it is not the real one; null when it is.</param>
public sealed record ProgramCheck(string? ExecutablePath, string? Problem)
{
    public bool IsTrusted => Problem is null;
}
