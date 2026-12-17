using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SCPSL.Modding.Patch;

public static class Entry
{
    internal const int LockTimeoutMs = 60_000;

    // All strings use UTF-16. The error buffer belongs to Core; capacity includes the terminator.
    [UnmanagedCallersOnly(EntryPoint = "SCPSL_Modding_PrepareGameV1", CallConvs = [typeof(CallConvCdecl)])]
    public static unsafe int PrepareGameV1(char* gameDirectory, char* error, uint capacity)
    {
        if (error == null || capacity == 0) return 1;
        error[0] = '\0';
        try
        {
            if (gameDirectory == null) throw new ArgumentNullException(nameof(gameDirectory));
            string directory = new string(gameDirectory);
            if (!Path.IsPathFullyQualified(directory))
                throw new ArgumentException("Game preparation requires an absolute game directory.");
            Prepare(Path.GetFullPath(directory));
            return 0;
        }
        catch (Exception ex)
        {
            int count = (int)Math.Min((uint)ex.Message.Length, capacity - 1);
            ex.Message.AsSpan(0, count).CopyTo(new Span<char>(error, count));
            error[count] = '\0';
            return 1;
        }
    }

    private static void Prepare(string gameDirectory)
    {
        using var gate = LockInstallation(Path.Combine(gameDirectory, ".modpatch.lock"));
        // Coordinate with older players only where their state already exists.
        string legacy = Path.Combine(gameDirectory, "modding");
        using var legacyGate = Directory.Exists(legacy) ? LockInstallation(Path.Combine(legacy, "modpatch.lock")) : null;
        if (legacyGate != null) LegacyRecovery.Resolve(gameDirectory);
        var identity = GamePreparation.Prepare(gameDirectory);
        FastResources.AudioSettings.RefreshIfEnabled(gameDirectory);
        // The NativeAOT patcher runs before MelonLoader starts its managed runtime.
        // Publish only the validated receipt values, for this process only.
        Environment.SetEnvironmentVariable("SCPSL_GAME_VERSION", identity.Version);
        Environment.SetEnvironmentVariable("SCPSL_METADATA_VERSION", identity.MetadataVersion.ToString(CultureInfo.InvariantCulture));
    }

    private static FileStream LockInstallation(string path)
    {
        long started = Environment.TickCount64;
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                if (Environment.TickCount64 - started >= LockTimeoutMs)
                    throw new IOException($"Timed out waiting for another patcher to release '{path}'. Close other game or patcher instances and retry.", ex);
                Thread.Sleep(100);
            }
        }
    }
}
