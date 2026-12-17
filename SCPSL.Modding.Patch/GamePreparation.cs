using System.Text.Json;
using SCPSL.ModPatch.Format;
using SCPSL_ModPatch.PatchUtils;

namespace SCPSL.Modding.Patch;

internal static class GamePreparation
{
    private const string Metadata = "SCPSL_Data/il2cpp_data/Metadata/global-metadata.dat";

    internal static CompletedPatch.Identity Prepare(string directory)
    {
        using var manifest = typeof(GamePreparation).Assembly.GetManifestResourceStream("SCPSL.Modding.Patch.patchinfo.json")
            ?? throw new InvalidDataException("The patch library is missing its embedded patchinfo.json.");
        byte[] bytes = new byte[checked((int)manifest.Length)];
        manifest.ReadExactly(bytes);
        PatchInfo info = PatchInfo.Parse(bytes);
        PatchTargetResolver.Validate(info);

        string path = Path.Combine(directory, "GameAssembly.dll");
        string stage = PreparedDataFile.StagePath(path);
        File.Delete(stage);
        using var metadata = new FileStream(Path.Combine(directory, Metadata), FileMode.Open, FileAccess.Read,
            FileShare.Read, PreparedDataFile.BufferSize);
        var identity = ReadExisting(path, metadata, info, out bool cacheHit);
        if (cacheHit) return identity!;
        identity ??= Install(path, metadata, info, stage);

        // This NativeAOT runtime stays loaded but normally never allocates again after
        // handoff. Return the large image and parser heaps once the session is out of scope.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        return identity;
    }

    private static CompletedPatch.Identity Install(string path, FileStream metadata, PatchInfo info, string stage)
    {
        // Reject blocked destinations before parsing. Keep the same input handle until replacement.
        using var original = PreparedDataFile.OpenForReplacement(path);
        PatchSession session = PatchSession.Load(path, original, metadata, info);
        session.Patcher.PatchGameAssembly();
        try
        {
            var staged = session.Patcher.WriteStage(path, original, stage, info.SourceSha256!, session.MetadataSha256);
            using var candidate = new FileStream(stage, FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                PreparedDataFile.BufferSize);
            candidate.Flush(flushToDisk: true);
            using var receipt = PatchStamp.VerifyStage(candidate, staged);
            if (receipt.RootElement.GetProperty("parserMetadataSha256").GetString() != session.MetadataSha256)
                throw new InvalidDataException("The staged metadata identity failed verification.");
            var identity = CompletedPatch.Validate(receipt.RootElement, candidate, info)
                ?? throw new InvalidDataException("The full patch receipt failed verification.");
            PreparedDataFile.Install(path, session.OriginalAssemblySha256, candidate);
            return identity;
        }
        finally { File.Delete(stage); }
    }

    private static JsonDocument? ReadReceipt(FileStream file) =>
        ModPatchResourceReader.ReadPayload(file) is { } payload ? JsonDocument.Parse(payload) : null;

    private static CompletedPatch.Identity? ReadExisting(string path, FileStream metadata, PatchInfo info, out bool cacheHit)
    {
        cacheHit = false;
        using var guard = File.OpenRead(path);
        using var receipt = ReadReceipt(guard);
        if (receipt == null) return null;
        var stamp = receipt.RootElement;
        if (CompletedPatch.Validate(stamp, guard, info) is not { } completed) return null;

        // A digest only memoizes a successful parse. A new digest must still get a chance
        // to qualify against the native layout, just like a pre-digest receipt.
        if (stamp.TryGetProperty("parserMetadataSha256", out var digest) &&
            string.Equals(digest.GetString(), ParserMetadata.Digest(metadata, completed.MetadataVersion),
                StringComparison.OrdinalIgnoreCase))
        {
            cacheHit = true;
            return completed;
        }

        var session = PatchSession.Load(path, guard, metadata, info, completed.Profile);
        if (session.Version?.ToString() != completed.Version)
            throw new InvalidDataException("The native game version disagrees with the patch receipt.");
        foreach (var group in stamp.GetProperty("patches").EnumerateArray())
        foreach (var write in group.GetProperty("writes").EnumerateArray())
        {
            if (write.TryGetProperty("patchMethodIndex", out var index) &&
                completed.Profile.methods.patchMethods[index.GetInt32()].patchPattern != null)
                session.Patcher.ValidateRecordedRange(group.GetProperty("method").GetString()!,
                    write.GetProperty("fileOffset").GetInt32(), write.GetProperty("afterHex").GetString()!.Length / 2);
        }
        return completed;
    }
}
