using System.Text.Json;
using System.Text.Json.Serialization;

namespace SCPSL_ModPatch.PatchUtils
{
    public class PatchInfo
    {
        public VersionRangeInfo[] versionRanges = Array.Empty<VersionRangeInfo>();

        internal string? SourceSha256 { get; private set; }

        internal static PatchInfo Parse(byte[] bytes)
        {
            using var reader = new StreamReader(new MemoryStream(bytes));
            var info = JsonSerializer.Deserialize(reader.ReadToEnd(), PatchInfoJsonContext.Default.PatchInfo)
                ?? throw new InvalidDataException("Patch info is null.");
            info.SourceSha256 = PatchTargetResolver.ComputeSha256(bytes).ToLowerInvariant();
            return info;
        }
    }

    public class VersionRangeInfo
    {
        public string versionRange = string.Empty;
        public string versionFrom = string.Empty;
        public string versionTo = string.Empty;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? version = null;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? gameAssemblySha256 = null;

        public string cleanLauncherPath = string.Empty;
        public string? cleanLauncherUrl = null;
        public int metadataVersion;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public byte? buildTypeOverride = null;
        public MethodsInfo methods = new();

        public override string ToString()
        {
            if (!string.IsNullOrEmpty(versionRange))
                return versionRange;
            if (gameAssemblySha256 != null)
                return $"SHA-256: {gameAssemblySha256}";
            if (version != null)
                return version;
            if (string.IsNullOrEmpty(versionFrom))
                return "Undefined version range";
            if (string.IsNullOrEmpty(versionTo))
                return versionFrom;
            return $"{versionFrom} – {versionTo}";
        }
    }

    public class MethodsInfo
    {
        public PatchMethodInfo[] patchMethods = Array.Empty<PatchMethodInfo>();
        public GameVersionMethodInfo? gameVersionMethod = null;
    }

    public class PatchMethodInfo
    {
        public string name = string.Empty;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? patchOffset = null; // Offset from the method start. Null means zero for offset patches.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? patchPattern = null; // Unique byte pattern inside the method.
        public int patternOffset = 0; // Offset from the pattern match. Requires patchPattern.
        public string patchData = string.Empty; // Hex-coded patch data.
        public int? patchSize = null; // Size of patching area.
        public bool nowarning = false; // Don't show a warning if the method doesn't exist.
        public string? patchifnotexists = null; // Patches the method if specified method doesn't exist.
    }

    public class GameVersionMethodInfo
    {
        public string name = "GameCore.Version$$.cctor";
        public bool autoFindOffsets = false;
        public bool hasDemoBuildTypes = false;
        public int majorOffset;
        public int minorOffset;
        public int revisionOffset;
        public int typeOffset;
    }
}
