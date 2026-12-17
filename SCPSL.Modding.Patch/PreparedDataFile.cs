using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace SCPSL.Modding.Patch;

internal static class PreparedDataFile
{
    internal const int BufferSize = 128 * 1024;
    // This file is reserved by the installation lock, on the destination volume.
    internal static string StagePath(string path) => path + ".scpsl-modding.tmp";

    internal static FileStream OpenForReplacement(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
            throw new IOException($"Cannot replace read-only or linked game file '{path}'.");

        // Request DELETE up front as required by ReplaceFile, and exclude writers until replacement.
        const uint readAndDelete = 0x80000000 | 0x10000;
        var handle = CreateFileW(path, readAndDelete, FileShare.Read | FileShare.Delete, 0, 3, 0, 0);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException($"Cannot replace '{path}': {new Win32Exception(error).Message}");
        }
        return new FileStream(handle, FileAccess.Read, BufferSize);
    }

    internal static void Install(string path, string originalHash, FileStream candidate)
    {
        candidate.Position = 0;
        byte[] expectedDigest = SHA256.HashData(candidate);
        // The source guard permits renames. Verify the current path again before swapping.
        using var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, BufferSize);
        Verify(current, Convert.FromHexString(originalHash), path);
        // Windows requires exclusive access to the replacement. Keep the exact stream
        // used for readback locked through both hashes, then release it at the swap.
        string stage = candidate.Name;
        candidate.Dispose();
        try
        {
            File.Replace(stage, path, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"Could not replace '{path}': {ex.Message}", ex);
        }
        using var installed = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize);
        Verify(installed, expectedDigest, path);
    }

    private static void Verify(FileStream stream, byte[] expected, string path)
    {
        if (!SHA256.HashData(stream).AsSpan().SequenceEqual(expected))
            throw new IOException($"Game file changed during data preparation: '{path}'.");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security,
        uint disposition, uint attributes, nint template);
}
