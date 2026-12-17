using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace SCPSL.FastResources;

internal static class Program
{
    private static int Main(string[] args)
    {
        string action = args.Length == 0 ? "status" : args[0];
        if (args.Length > 2 || action is not ("status" or "apply" or "restore"))
        {
            Console.Error.WriteLine("Usage: SCPSL.FastResources.exe [status|apply|restore] [game-directory]");
            Console.Error.WriteLine("Default is status next to the tool. Apply enables automatic refresh with the updated player.");
            return action is "--help" or "-h" ? 0 : 2;
        }

        try
        {
            string root = Path.GetFullPath(args.Length == 2 ? args[1] : AppContext.BaseDirectory);
            Console.WriteLine(Path.Combine(root, "SCPSL_Data", "resources.assets"));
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
