#include <Windows.h>
#include <cstdio>
#include "Exports.h"

// The offline fixture also copies this DLL to the bootstrap path. Record the
// handoff before Unity starts, without loading a real runtime or game assembly.
extern "C" __declspec(dllexport) int __cdecl MelonLoader_OfflineAdvance(int stage)
{
    std::printf("offline %d\n", stage);
    return stage == 0 && !wcsstr(GetCommandLineW(), L"--stub-reject-offline");
}

extern "C" __declspec(dllexport) int __cdecl MelonLoader_Initialize(HMODULE bootstrap, HMODULE unity)
{
    if (bootstrap != GetModuleHandleW(L"MelonLoader.Bootstrap.dll") ||
        unity != GetModuleHandleW(L"UnityPlayer.dll") || GetModuleHandleW(L"GameAssembly.dll"))
        return -2;
    char metadata[32]{}, wind[8]{};
    GetEnvironmentVariableA("SCPSL_METADATA_VERSION", metadata, sizeof(metadata));
    GetEnvironmentVariableA("SCPSL_PRELOAD_WIND", wind, sizeof(wind));
    std::printf("bootstrap %s %s\n", metadata, wind);
    if (wcsstr(GetCommandLineW(), L"--stub-failure"))
        return -1;
    return wcsstr(GetCommandLineW(), L"--no-mods") ? 1 : 0;
}

int UnityMain(HINSTANCE /*hInstance*/, HINSTANCE /*hPrevInstance*/, LPWSTR /*lpCmdLine*/, int /*nShowCmd*/)
{
    // Keep the same symbol lookup import that the packaged bootstrap expects.
    const HMODULE player = GetModuleHandleW(nullptr);
    if (!GetProcAddress(player, "D3D12SDKVersion") || !GetProcAddress(player, "D3D12SDKPath"))
        return 72;
    // Distinguish a successful Unity handoff in the isolated launcher test.
    return 73;
}

int UnityMain2(HINSTANCE /*hInstance*/, LPCWSTR /*customDataFolder*/, LPWSTR /*lpCmdLine*/, int /*nShowCmd*/)
{
    return 0;
}
