using System.Text.Json;
using SCPSL_ModPatch.PatchUtils;

namespace SCPSL.Modding.Patch;

internal static class CompletedPatch
{
    internal sealed record Identity(VersionRangeInfo Profile, string Version)
    {
        internal int MetadataVersion => Profile.metadataVersion;
    }

    internal static Identity? Validate(JsonElement stamp, FileStream file, PatchInfo info)
    {
        if (!LegacyStamp.CheckLegacyStamp(stamp, file)) return null; // An explicit version edit can precede patching.
        if (!string.Equals(stamp.GetProperty("patchInfoSha256").GetString(), info.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GameAssembly.dll was patched with different patchinfo.json. Restore clean game files before applying this patch set.");
        string version = stamp.GetProperty("gameVersion").GetString()
            ?? throw new InvalidDataException("The ModPatch receipt has no game version.");
        var profile = PatchTargetResolver.Resolve(info, stamp.GetProperty("baseDllSha256").GetString()!, new Version(version));
        if (stamp.GetProperty("profile").GetString() != profile.ToString() ||
            stamp.GetProperty("metadataVersion").GetInt32() != profile.metadataVersion)
            throw new InvalidDataException("The ModPatch receipt does not match its patch profile.");
        var indices = new HashSet<int>();
        bool buildType = false;
        foreach (var group in stamp.GetProperty("patches").EnumerateArray())
        foreach (var write in group.GetProperty("writes").EnumerateArray())
        {
            if (!write.TryGetProperty("fileOffset", out _) || !write.TryGetProperty("afterHex", out _))
                throw new InvalidDataException("This old ModPatch receipt lacks verifiable patch bytes. Restore clean game files before patching.");
            if (write.TryGetProperty("patchMethodIndex", out var index))
            {
                int i = index.GetInt32();
                if ((uint)i >= profile.methods.patchMethods.Length || group.GetProperty("method").GetString() != profile.methods.patchMethods[i].name)
                    throw new InvalidDataException("A recorded patch method does not match patchinfo.json.");
                byte[] encoded = Patcher.EncodePatch(profile.methods.patchMethods[i], interactive: false);
                if (!Convert.FromHexString(write.GetProperty("afterHex").GetString()!).AsSpan().SequenceEqual(encoded))
                    throw new InvalidDataException("Recorded patch bytes do not match patchinfo.json.");
                indices.Add(i);
            }
            else if (write.GetProperty("source").GetString() == "buildTypeOverride")
            {
                if (profile.buildTypeOverride is not byte expected ||
                    group.GetProperty("method").GetString() != profile.methods.gameVersionMethod?.name ||
                    !Convert.FromHexString(write.GetProperty("afterHex").GetString()!).AsSpan().SequenceEqual(new[] { expected }))
                    throw new InvalidDataException("The recorded build-type override does not match patchinfo.json.");
                buildType = true;
            }
        }
        for (int i = 0; i < profile.methods.patchMethods.Length; i++)
        {
            var method = profile.methods.patchMethods[i];
            if (!indices.Contains(i) && !method.nowarning && string.IsNullOrEmpty(method.patchifnotexists))
                throw new InvalidDataException($"The ModPatch receipt is missing required patch '{method.name}'. Restore clean game files before patching.");
        }
        if (profile.buildTypeOverride.HasValue && !buildType)
            throw new InvalidDataException("The ModPatch receipt is missing its required build-type override.");
        return new Identity(profile, version);
    }
}
