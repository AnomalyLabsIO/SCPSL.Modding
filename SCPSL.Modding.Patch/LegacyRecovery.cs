using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace SCPSL.Modding.Patch;

internal static class LegacyRecovery
{
    // The caller holds the same installation lock as the previous CLI launcher.
    internal static void Resolve(string gameDirectory)
    {
        const string executable = "SCPSL ModPatch.exe";
        string attempt = Path.Combine(gameDirectory, "modding", "modpatch-run");
        if (!Directory.Exists(attempt)) return;
        if ((File.GetAttributes(attempt) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Cannot clean a redirected patch attempt directory: '{attempt}'.");
        string pending = Path.Combine(attempt, "pending");
        string report = Path.Combine(attempt, "result.json");
        bool interrupted = File.Exists(pending);
        if (interrupted)
        {
            string[] paths = [Path.Combine(attempt, executable), Path.Combine(gameDirectory, executable),
                Path.Combine(gameDirectory, "modding", "tools", "ModPatch", executable)];
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
            {
                using (process)
                {
                    try
                    {
                        if (process.MainModule?.FileName is string path && paths.Contains(path, StringComparer.OrdinalIgnoreCase)
                            && !process.WaitForExit(Entry.LockTimeoutMs))
                            throw new IOException($"Timed out waiting for '{path}' to finish. Close the old patcher and retry.");
                    }
                    catch (InvalidOperationException) when (process.HasExited) { }
                    catch (Win32Exception) when (process.HasExited) { }
                }
            }
        }

        try
        {
            if (interrupted)
            {
                string assembly = Path.Combine(gameDirectory, "GameAssembly.dll");
                using var record = SCPSL.ModPatch.Format.ModPatchResourceReader.Read(assembly);
                if (record != null && !Completed(report))
                    throw new InvalidDataException($"ModPatch was interrupted after writing '{assembly}'. Supply clean game files for this player build and start it again.");
                File.Delete(pending);
            }
        }
        finally
        {
            File.Delete(Path.Combine(attempt, executable));
            File.Delete(Path.Combine(attempt, "patchinfo.json"));
            File.Delete(report);
            foreach (string temporary in Directory.EnumerateFiles(attempt, "result.json.*.tmp")) File.Delete(temporary);
            if (!Directory.EnumerateFileSystemEntries(attempt).Any()) Directory.Delete(attempt);
        }
    }

    private static bool Completed(string report)
    {
        if (!File.Exists(report)) return false;
        try
        {
            using var file = File.OpenRead(report);
            using var doc = JsonDocument.Parse(file);
            var result = doc.RootElement;
            return result.GetProperty("success").GetBoolean() && result.GetProperty("stage").GetString() == "complete"
                && result.GetProperty("command").GetString() == "patch" && result.GetProperty("exitCode").GetInt32() == 0;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
