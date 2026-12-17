using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SCPSL.Modding.Core;

public class Entry
{
    [UnmanagedCallersOnly(
        EntryPoint = "SCPSL_Modding_Initialize",
        CallConvs = new[] { typeof(CallConvCdecl) })]
    public static unsafe int InitializeNative(delegate* unmanaged[Cdecl]<char*, char*, uint, int> prepareGame)
    {
        try
        {
            string gameDirectory = Path.GetDirectoryName(Environment.ProcessPath)
                ?? throw new InvalidOperationException("Could not locate the running SCPSL.exe.");
            if (prepareGame == null) throw new InvalidOperationException("The player did not supply the native patch function.");
            const int capacity = 2048;
            char* error = stackalloc char[capacity];
            error[0] = '\0';
            fixed (char* directory = gameDirectory)
            {
                if (prepareGame(directory, error, capacity) != 0)
                {
                    error[capacity - 1] = '\0';
                    throw new InvalidOperationException(error[0] == '\0' ? "Native game preparation failed." : new string(error));
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            string message = $"Could not prepare SCP: Secret Laboratory to start.\n\n{ex.Message}";
            try { Console.Error.WriteLine(ex); }
            catch (IOException) { /* The GUI player can have no writable stderr. */ }
            MessageBoxW(0, message, "SCP: Secret Laboratory - Modding Core", 0x10);
            return -1;
        }
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
