using System.Text.Json.Serialization;

namespace Il2CppDumper;

// Keep the upstream field names and formatting without runtime JSON reflection.
[JsonSourceGenerationOptions(IncludeFields = true, WriteIndented = true)]
[JsonSerializable(typeof(ScriptJson))]
[JsonSerializable(typeof(StringLiteralJson[]))]
public partial class DumperJsonContext : JsonSerializerContext;

public sealed class StringLiteralJson
{
    public string value;
    public string address;
}
