#include "PrecompiledHeader.h"
#include "ModdingBootstrap.h"
#include "../UnityPlayerStub/Exports.h"
#include <cstdlib>

// Hint that the discrete gpu should be enabled on optimus/enduro systems
// NVIDIA docs: http://developer.download.nvidia.com/devzone/devcenter/gamegraphics/files/OptimusRenderingPolicies.pdf
// AMD forum post: http://devgurus.amd.com/thread/169965
extern "C"
{
    __declspec(dllexport) DWORD NvOptimusEnablement = 0x00000001;
    __declspec(dllexport) int AmdPowerXpressRequestHighPerformance = 1;
}


int WINAPI wWinMain(HINSTANCE hInstance, HINSTANCE, LPWSTR lpCmdLine, int nShowCmd)
{
    if (!InitializeModding())
        return EXIT_FAILURE;

    return UnityMain(hInstance, nullptr, lpCmdLine, nShowCmd);
}
