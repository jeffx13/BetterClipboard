using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Import;

/// <summary>The encryption Windows uses for its pinned items.</summary>
public static class DpapiNg
{
    private const string LocalUserDescriptor = "LOCAL=user";

    public static byte[] Unprotect(byte[] blob)
    {
        int status = NCryptUnprotectSecret(0, NCRYPT_SILENT_FLAG, blob, (uint)blob.Length, 0, 0, out nint data, out uint length);
        if (status != 0)
        {
            throw new CryptographicException(status);
        }

        return CopyAndFree(data, length);
    }

    public static byte[] Protect(byte[] plaintext, string descriptor = LocalUserDescriptor)
    {
        int status = NCryptCreateProtectionDescriptor(descriptor, 0, out nint handle);
        if (status != 0)
        {
            throw new CryptographicException(status);
        }

        try
        {
            status = NCryptProtectSecret(handle, NCRYPT_SILENT_FLAG, plaintext, (uint)plaintext.Length, 0, 0, out nint blob, out uint length);
            if (status != 0)
            {
                throw new CryptographicException(status);
            }

            return CopyAndFree(blob, length);
        }
        finally
        {
            NCryptCloseProtectionDescriptor(handle);
        }
    }

    private static byte[] CopyAndFree(nint pointer, uint length)
    {
        try
        {
            var bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, (int)length);
            return bytes;
        }
        finally
        {
            // The native buffer may hold plaintext secrets; wipe it before returning it to the heap.
            unsafe
            {
                new Span<byte>((void*)pointer, (int)length).Clear();
            }

            LocalFree(pointer);
        }
    }
}
