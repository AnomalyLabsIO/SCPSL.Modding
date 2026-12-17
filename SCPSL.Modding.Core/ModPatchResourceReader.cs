using System.Text.Json;

namespace SCPSL.Modding.Core;

public class ModPatchResourceReader
{
    public const string ResourceName = SCPSL.ModPatch.Format.ModPatchResourceReader.ResourceName;

    /// <summary>Returns null if the neutral ModPatch resource is absent. The caller owns the document.</summary>
    public static JsonDocument? Read(string dllPath) => SCPSL.ModPatch.Format.ModPatchResourceReader.Read(dllPath);
}
