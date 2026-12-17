using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SCPSL_ModPatch.PatchUtils;

// Only the parser profile supplies the schema. Unity's original file stays untouched.
internal static class ParserMetadata
{
    private static void Normalize(Span<byte> header, int schema)
    {
        if (header.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(header) != 0xFAB11BAF)
            throw new InvalidDataException("Invalid global-metadata.dat signature.");
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], schema);
    }

    internal static byte[] Read(FileStream file, int schema)
    {
        file.Position = 0;
        byte[] data = GC.AllocateUninitializedArray<byte>(checked((int)file.Length));
        file.ReadExactly(data);
        Normalize(data, schema);
        return data;
    }

    internal static string Digest(FileStream file, int schema)
    {
        file.Position = 0;
        byte[] header = new byte[8];
        if (file.Length < header.Length) throw new InvalidDataException("Invalid global-metadata.dat signature.");
        file.ReadExactly(header);
        Normalize(header, schema);
        using var hash = SHA256.Create();
        hash.TransformBlock(header, 0, header.Length, null, 0);
        return Convert.ToHexString(hash.ComputeHash(file));
    }
}
