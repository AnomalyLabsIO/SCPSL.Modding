using System.Buffers.Binary;
using System.ComponentModel;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using SCPSL.ModPatch.Format;

namespace SCPSL_ModPatch.PatchUtils;

internal static class PeResourceWriter
{
    internal static void Update(string path, byte[] data, byte[] source)
    {
        IntPtr update = BeginUpdateResourceW(path, false);
        if (update == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!UpdateResourceW(update, (IntPtr)ModPatchResourceReader.RawDataType, ModPatchResourceReader.ResourceName, 0, data, (uint)data.Length))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            EndUpdateResourceW(update, true);
            throw error;
        }
        if (!EndUpdateResourceW(update, false)) throw new Win32Exception(Marshal.GetLastWin32Error());
        PreserveOverlay(path, source);
    }

    // UpdateResource can discard everything after the last raw section and leave a stale certificate pointer.
    // Preserve those original bytes. Changing the executable still invalidates any original signature.
    private static void PreserveOverlay(string path, byte[] source)
    {
        using var input = new PEReader(new MemoryStream(source));
        int oldEnd = RawEnd(input.PEHeaders);
        var overlay = source.AsSpan(oldEnd);
        if (overlay.IsEmpty) return;
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var output = new PEReader(file, PEStreamOptions.LeaveOpen);
        int newEnd = RawEnd(output.PEHeaders);
        if (file.Length < newEnd) throw new InvalidDataException("Truncated PE section after resource update.");
        // COFF/debug offsets into an overlay need a format-specific relocation when the overlay moves.
        if (newEnd != oldEnd && (input.PEHeaders.CoffHeader.PointerToSymbolTable >= oldEnd ||
            input.PEHeaders.SectionHeaders.Any(s => s.PointerToRelocations >= oldEnd || s.PointerToLineNumbers >= oldEnd) ||
            input.ReadDebugDirectory().Any(d => d.DataPointer >= oldEnd)))
            throw new InvalidDataException("Cannot relocate this image's external COFF or debug data.");
        file.Position = newEnd;
        file.Write(overlay);
        file.SetLength(file.Position);
        var certificate = input.PEHeaders.PEHeader!.CertificateTableDirectory;
        if (certificate.Size == 0) return;
        int relative = certificate.RelativeVirtualAddress - oldEnd; // This directory uses a file offset.
        if (relative < 0 || certificate.Size < 0 || relative > overlay.Length - certificate.Size)
            throw new InvalidDataException("Invalid PE certificate table in the input image.");
        var header = output.PEHeaders.PEHeader!;
        int directoriesOffset = header.Magic == PEMagic.PE32Plus ? 112 : 96;
        file.Position = output.PEHeaders.PEHeaderStartOffset + directoriesOffset + 4 * 8;
        Span<byte> entry = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(entry, checked(newEnd + relative));
        BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(4), certificate.Size);
        file.Write(entry);
    }

    private static int RawEnd(PEHeaders headers) => headers.SectionHeaders.Max(s => checked(s.PointerToRawData + s.SizeOfRawData));

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BeginUpdateResourceW(string path, bool deleteExisting);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateResourceW(IntPtr handle, IntPtr type, string name, ushort language, byte[] data, uint size);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool EndUpdateResourceW(IntPtr handle, bool discard);
}
