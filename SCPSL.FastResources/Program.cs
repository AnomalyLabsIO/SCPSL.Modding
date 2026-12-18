using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace SCPSL.FastResources;

internal static class Program
{
    private static int Main(string[] args)
    {
        string action = args.Length == 0 ? "status" : args[0];
        if (args.Length > 2 || action is not ("status" or "apply" or "restore" or "refresh"))
        {
            Console.Error.WriteLine("Usage: SCPSL.FastResources.exe [status|apply|refresh|restore] [game-directory]");
            Console.Error.WriteLine("Apply opts in. Refresh checks opted-in assets before launch and writes JSON to stdout.");
            return action is "--help" or "-h" ? 0 : 2;
        }

        try
        {
            string root = Path.GetFullPath(args.Length == 2 ? args[1] : AppContext.BaseDirectory);
            if (action != "refresh") Console.WriteLine(Path.Combine(root, "SCPSL_Data", "resources.assets"));
            using var gate = action == "status" ? null : LockOffline(root);
            Console.WriteLine(AudioSettings.Run(root, action));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or InvalidOperationException or Win32Exception or JsonException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static FileStream LockOffline(string root)
    {
        foreach (var player in Process.GetProcessesByName("SCPSL"))
        {
            using (player)
                if (string.Equals(player.MainModule?.FileName, Path.Combine(root, "SCPSL.exe"), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Close this copy of SCP:SL before changing audio settings.");
        }
        return new FileStream(Path.Combine(root, ".modpatch.lock"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }
}
