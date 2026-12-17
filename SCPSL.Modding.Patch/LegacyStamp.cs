using System.Text.Json;

namespace SCPSL.Modding.Patch;

internal static class LegacyStamp
{
    internal static bool CheckLegacyStamp(JsonElement stamp, FileStream file)
    {
        if (stamp.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException("Unsupported ModPatch record schema.");
        if (stamp.GetProperty("metadataVersion").GetInt32() <= 0)
            throw new InvalidDataException("Invalid metadata version.");
        foreach (string field in new[] { "baseDllSha256", "patchInfoSha256" })
        {
            string hash = Text(stamp, field);
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException($"Invalid {field}.");
        }
        Text(stamp, "modPatchVersion");
        Text(stamp, "profile");
        foreach (string field in new[] { "gameVersion", "gameBuildType", "unityVersion" })
            if (stamp.GetProperty(field).ValueKind != JsonValueKind.Null) Text(stamp, field);

        bool configured = false;
        var methods = new HashSet<string>(StringComparer.Ordinal);
        var indices = new HashSet<int>();
        var ranges = new List<(int Start, long End)>();
        foreach (var group in stamp.GetProperty("patches").EnumerateArray())
        {
            var writes = group.GetProperty("writes");
            if (!methods.Add(Text(group, "method")) || writes.GetArrayLength() == 0)
                throw new InvalidDataException("Duplicate patch method or empty write list.");
            foreach (var write in writes.EnumerateArray())
            {
                if (write.TryGetProperty("verified", out var verified) && verified.ValueKind != JsonValueKind.True)
                    throw new InvalidDataException("Invalid legacy verified marker.");
                bool indexed = write.TryGetProperty("patchMethodIndex", out var index);
                if (indexed)
                {
                    int patchIndex = index.GetInt32();
                    if (patchIndex < 0 || !indices.Add(patchIndex) || write.TryGetProperty("source", out _))
                        throw new InvalidDataException("Invalid configured patch index.");
                    configured = true;
                    // Earlier schema-1 writers recorded only the configured method index.
                    if (!write.TryGetProperty("fileOffset", out _) && !write.TryGetProperty("beforeHex", out _)
                        && !write.TryGetProperty("afterHex", out _)) continue;
                }
                else
                {
                    string source = Text(write, "source");
                    if (source == "buildTypeOverride") configured = true;
                    else if (source != "gameVersionEdit") throw new InvalidDataException($"Unknown patch write source '{source}'.");
                }

                int start = write.GetProperty("fileOffset").GetInt32();
                string before = Text(write, "beforeHex");
                string after = Text(write, "afterHex");
                if (before.Length != after.Length || !before.All(Uri.IsHexDigit) || (!indexed && after.Length != 2))
                    throw new InvalidDataException("Invalid patch bytes.");
                byte[] expected = Convert.FromHexString(after);
                long end = (long)start + expected.Length;
                if (start < 0 || end > file.Length || ranges.Any(range => start < range.End && range.Start < end))
                    throw new InvalidDataException("Invalid patch byte range.");
                ranges.Add((start, end));
                file.Position = start;
                foreach (byte value in expected)
                    if (file.ReadByte() != value) throw new InvalidDataException($"Recorded patch bytes disagree with the DLL at offset {start}.");
            }
        }
        return configured;
    }

    private static string Text(JsonElement parent, string field)
    {
        string? value = parent.GetProperty(field).GetString();
        return !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidDataException($"Invalid {field}.");
    }
}
