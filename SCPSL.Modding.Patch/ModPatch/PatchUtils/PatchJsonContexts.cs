using System.Text.Json;
using System.Text.Json.Serialization;

namespace SCPSL_ModPatch.PatchUtils;

// Preserve the manifest's public fields, comments, trailing commas and case-insensitive
// property matching without requiring a reflection-based serializer in NativeAOT.
[JsonSourceGenerationOptions(IncludeFields = true, PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(PatchInfo))]
internal partial class PatchInfoJsonContext : JsonSerializerContext { }

// Schema-1 receipt names and the legacy write-only "verified" property stay unchanged.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PatchStamp.Stamp))]
internal partial class PatchStampJsonContext : JsonSerializerContext { }
