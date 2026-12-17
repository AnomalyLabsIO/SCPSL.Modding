using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using SCPSL.ModPatch.Format;

namespace SCPSL_ModPatch.PatchUtils;

internal static class PatchStamp
{
    internal sealed record Stamp(int SchemaVersion, string BaseDllSha256, string ModPatchVersion, string PatchInfoSha256,
        string Profile, string? GameVersion, string? GameBuildType, string? UnityVersion, int MetadataVersion, List<Method> Patches,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ParserMetadataSha256 = null);
    internal sealed record Method([property: JsonPropertyName("method")] string MethodName, List<Write> Writes);
    internal sealed record Write(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PatchMethodIndex,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FileOffset,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BeforeHex,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AfterHex)
    {
        // Older schema-1 writers emitted this marker. Validate it only when reading an old record.
        [JsonPropertyName("verified")]
        public bool LegacyVerified
        {
            set
            {
                if (!value) throw new InvalidDataException("Invalid legacy verified field in ModPatch resource.");
            }
        }
    }

    internal sealed record StagedImage(byte[] Image, byte[] Payload, List<Method> Methods);

    internal static StagedImage WriteStage(string path, FileStream original, string stage, byte[] image, string inputHash, string feedHash,
        string metadataHash, VersionRangeInfo profile, GameVersion? version, IReadOnlyList<AppliedWrite> writes)
    {
        original.Position = 0;
        byte[]? previous = ModPatchResourceReader.ReadPayload(original);
        var prior = previous == null ? null : JsonSerializer.Deserialize(previous, PatchStampJsonContext.Default.Stamp)
            ?? throw new InvalidDataException("Invalid ModPatch resource.");
        if (prior != null && (prior.SchemaVersion != 1 || prior.Patches == null ||
            prior.BaseDllSha256 is not { Length: 64 } || !prior.BaseDllSha256.All(Uri.IsHexDigit)))
            throw new InvalidDataException("Unsupported or invalid ModPatch resource.");
        var methods = prior?.Patches ?? new List<Method>();
        // Only version edits can precede the one supported game patch. Carry their net effects forward.
        foreach (var method in methods)
        foreach (var write in method.Writes)
        {
            if (write.Source != "gameVersionEdit" || write.PatchMethodIndex != null)
                throw new InvalidDataException("GameAssembly.dll has already been patched. Restore the clean DLL before patching again.");
            if (write.FileOffset is not int offset || offset < 0 || offset >= original.Length ||
                write.BeforeHex?.Length != 2 || !write.BeforeHex.All(Uri.IsHexDigit) ||
                write.AfterHex?.Length != 2 || !write.AfterHex.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid version edit in the existing ModPatch resource.");
            original.Position = offset;
            if (original.ReadByte() != Convert.FromHexString(write.AfterHex)[0])
                throw new InvalidDataException("The existing version edit does not match GameAssembly.dll.");
        }
        foreach (var write in writes) Record(methods, write);
        methods.RemoveAll(method => method.Writes.Count == 0);
        string baseHash = prior?.BaseDllSha256 ?? Unpacker.GetBaseHash(path, inputHash).ToLowerInvariant();
        var stamp = new Stamp(1, baseHash, typeof(PatchStamp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
            feedHash, profile.ToString(), version?.ToString(), version?.type?.ToString(),
            PatchSession.ReadUnityVersion(Path.GetDirectoryName(Path.GetFullPath(path))!), profile.metadataVersion, methods, metadataHash);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(stamp, PatchStampJsonContext.Default.Stamp);

        using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            output.Write(image);
        PeResourceWriter.Update(stage, payload, image);
        return new StagedImage(image, payload, methods);
    }

    internal static JsonDocument VerifyStage(FileStream finished, StagedImage staged)
    {
        byte[]? payload = ModPatchResourceReader.ReadPayload(finished);
        if (payload == null || !payload.AsSpan().SequenceEqual(staged.Payload))
            throw new InvalidDataException("ModPatch resource failed readback.");
        finished.Position = 0;
        using var sourcePe = new PEReader(new MemoryStream(staged.Image));
        using var finalPe = new PEReader(finished, PEStreamOptions.LeaveOpen);
        foreach (var entry in staged.Methods.SelectMany(method => method.Writes))
        {
            int offset = entry.FileOffset!.Value;
            byte[] expected = Convert.FromHexString(entry.AfterHex!);
            foreach (var section in sourcePe.PEHeaders.SectionHeaders)
            {
                int delta = offset - section.PointerToRawData;
                if (delta < 0 || delta >= section.SizeOfRawData) continue;
                var range = new DirectoryEntry(checked(section.VirtualAddress + delta), expected.Length);
                if (!finalPe.PEHeaders.TryGetDirectoryOffset(range, out int mapped) || mapped != offset)
                    throw new InvalidDataException("A recorded patch range moved while writing PE resources.");
                break;
            }
            VerifyBytes(finished, offset, expected);
        }
        return JsonDocument.Parse(payload);
    }

    private static void Record(List<Method> methods, AppliedWrite applied)
    {
        var group = methods.FirstOrDefault(method => method.MethodName == applied.Method);
        if (group == null) methods.Add(group = new Method(applied.Method, new List<Write>()));
        // A configured patch can supersede an earlier version byte anywhere in its resolved range.
        string? before = null;
        foreach (var method in methods)
        {
            foreach (var old in method.Writes.Where(w => w.FileOffset >= applied.Offset &&
                w.FileOffset < (long)applied.Offset + applied.After.Length).ToArray())
            {
                if (applied.Source != null && old.FileOffset == applied.Offset) before = old.BeforeHex!;
                method.Writes.Remove(old);
            }
        }
        if (applied.PatchMethodIndex.HasValue)
            group.Writes.Add(new Write(applied.PatchMethodIndex, null, applied.Offset,
                Convert.ToHexString(applied.Before).ToLowerInvariant(), Convert.ToHexString(applied.After).ToLowerInvariant()));
        else
        {
            before ??= Convert.ToHexString(applied.Before).ToLowerInvariant();
            string after = Convert.ToHexString(applied.After).ToLowerInvariant();
            if (applied.Source != "gameVersionEdit" || before != after)
                group.Writes.Add(new Write(null, applied.Source, applied.Offset, before, after));
        }
    }

    private static void VerifyBytes(FileStream file, int offset, byte[] expected)
    {
        file.Position = offset;
        using var reader = new BinaryReader(file, System.Text.Encoding.UTF8, leaveOpen: true);
        if (!reader.ReadBytes(expected.Length).AsSpan().SequenceEqual(expected))
            throw new InvalidDataException("A recorded patch write does not match the finished DLL.");
    }

}
