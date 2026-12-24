#pragma once

#include <Windows.h>

// The synchronous path has no deferred callback to mark the caller. Check the
// current thread's unwind metadata against the entry resolved by IL2CPP.
extern "C" __declspec(dllexport) int __cdecl ScpslInConnectorInitializer(void* methodEntry) noexcept
{
#if defined(_M_X64) && !defined(_M_ARM64EC)
    if (!methodEntry)
        return 0;
    const auto entry = reinterpret_cast<DWORD64>(methodEntry);
    DWORD64 imageBase = 0;
    const auto target = RtlLookupFunctionEntry(entry, &imageBase, nullptr);
    if (!target || entry != imageBase + target->BeginAddress)
        return 0;

    CONTEXT frame{};
    RtlCaptureContext(&frame);
    ULONG_PTR low, high;
    GetCurrentThreadStackLimits(&low, &high);
    for (int depth = 0; depth < 64 && frame.Rip && frame.Rsp >= low && frame.Rsp < high; ++depth)
    {
        // After the captured frame, RIP points just past the call instruction.
        const auto pc = depth ? frame.Rip - 1 : frame.Rip;
        const auto function = RtlLookupFunctionEntry(pc, &imageBase, nullptr);
        if (!function)
            break;
        if (depth && function == target)
            return 1;

        const auto sp = frame.Rsp;
        PVOID handlerData;
        DWORD64 establisher;
        RtlVirtualUnwind(UNW_FLAG_NHANDLER, imageBase, pc, function, &frame,
            &handlerData, &establisher, nullptr);
        if (frame.Rsp <= sp)
            break;
    }
#else
    (void)methodEntry;
#endif
    return 0;
}
