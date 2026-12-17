using System;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(MenuSmoke), "MenuSmoke", "1.0.0", "SCPSL")]
[assembly: MelonGame("Northwood", "SCPSL")]

// Test only. Build with -p:GameDir=<copy> after first-run interop generation.
// Copy just SCPSL.MenuSmoke.dll into Mods and launch with --scpsl-menu-smoke.
public sealed class MenuSmoke : MelonMod
{
    private long quitAt;
    private int frames;

    public override void OnSceneWasInitialized(int buildIndex, string sceneName)
    {
        if (sceneName != "NewMainMenu" || !Array.Exists(Environment.GetCommandLineArgs(), a => a == "--scpsl-menu-smoke"))
            return;
        LoggerInstance.Msg($"Initialized {sceneName} (scene {buildIndex}).");
        quitAt = Environment.TickCount64 + 5000;
    }

    public override void OnUpdate()
    {
        if (quitAt == 0 || ++frames < 30 || Environment.TickCount64 < quitAt) return;
        quitAt = 0;
        LoggerInstance.Msg($"Received {frames} menu updates. Requesting Application.Quit().");
        Application.Quit();
    }

    public override void OnApplicationQuit() => LoggerInstance.Msg("Received OnApplicationQuit.");
}
