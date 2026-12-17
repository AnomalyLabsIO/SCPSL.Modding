#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;

namespace SCPSL.ModPatch.Format;

/// <summary>Reads a native PE file on disk. This file can be linked directly into a .NET 6 consumer.</summary>
public static class ModPatchResourceReader
{
    public const string ResourceName = "SCPSL_MODPATCH";
    internal const int RawDataType = 10;
    private const uint DirectoryFlag = 0x80000000;

    /// <summary>Returns null if the neutral ModPatch resource is absent. The caller owns the document.</summary>
    public static JsonDocument? Read(string dllPath)
    {
        using var file = File.Open(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        byte[]? data = ReadPayload(file);
        return data == null ? null : JsonDocument.Parse(data);
    }

    internal static byte[]? ReadPayload(Stream file)
    {
        using var pe = new PEReader(file, PEStreamOptions.LeaveOpen);
        var directory = pe.PEHeaders.PEHeader?.ResourceTableDirectory ?? default;
        if (directory.Size == 0) return null;
        var section = pe.GetSectionData(directory.RelativeVirtualAddress);
        if (directory.Size < 0 || directory.Size > section.Length)
            throw new InvalidDataException("Invalid PE resource directory size.");
        var tree = section.GetContent(0, directory.Size).AsSpan();
        int type = FindEntry(tree, 0, RawDataType, null, subdirectory: true);
        if (type < 0) return null;
        int name = FindEntry(tree, type, 0, ResourceName, subdirectory: true);
        if (name < 0) return null;
        int leaf = FindEntry(tree, name, 0, null, subdirectory: false);
        if (leaf < 0) return null;
        var entry = Slice(tree, leaf, 16);
        int rva = BinaryPrimitives.ReadInt32LittleEndian(entry);
        int size = BinaryPrimitives.ReadInt32LittleEndian(entry.Slice(4));
        var block = pe.GetSectionData(rva);
        if (size <= 0 || size > block.Length) throw new InvalidDataException("Invalid ModPatch resource size.");
        return block.GetReader(0, size).ReadBytes(size);
    }

    private static int FindEntry(ReadOnlySpan<byte> tree, int offset, uint id, string? name, bool subdirectory)
    {
        var header = Slice(tree, offset, 16);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(12))
                  + BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(14));
        var entries = Slice(tree, checked(offset + 16), count * 8);
        for (int i = 0; i < entries.Length; i += 8)
        {
            uint key = BinaryPrimitives.ReadUInt32LittleEndian(entries.Slice(i));
            if (name == null ? key != id : !NameMatches(tree, key, name)) continue;
            uint target = BinaryPrimitives.ReadUInt32LittleEndian(entries.Slice(i + 4));
            if (((target & DirectoryFlag) != 0) != subdirectory)
                throw new InvalidDataException("Invalid ModPatch resource directory entry.");
            return (int)(target & ~DirectoryFlag);
        }
        return -1;
    }

    private static bool NameMatches(ReadOnlySpan<byte> tree, uint key, string name)
    {
        if ((key & DirectoryFlag) == 0) return false;
        int offset = (int)(key & ~DirectoryFlag);
        int chars = BinaryPrimitives.ReadUInt16LittleEndian(Slice(tree, offset, 2));
        return chars == name.Length && Encoding.Unicode.GetString(Slice(tree, offset + 2, chars * 2)) == name;
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> tree, int offset, int size)
    {
        if (offset < 0 || offset > tree.Length - size) throw new InvalidDataException("Invalid PE resource offset.");
        return tree.Slice(offset, size);
    }
}
