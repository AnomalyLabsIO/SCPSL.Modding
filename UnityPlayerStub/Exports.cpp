#include <wtypes.h>
#include "Exports.h"

int UnityMain(HINSTANCE /*hInstance*/, HINSTANCE /*hPrevInstance*/, LPWSTR /*lpCmdLine*/, int /*nShowCmd*/)
{
    // Distinguish a successful Unity handoff in the isolated launcher test.
    return 73;
}

int UnityMain2(HINSTANCE /*hInstance*/, LPCWSTR /*customDataFolder*/, LPWSTR /*lpCmdLine*/, int /*nShowCmd*/)
{
    return 0;
}
