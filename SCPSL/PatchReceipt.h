#pragma once

#include <optional>
#include <string>

struct PatchIdentity
{
    std::wstring gameVersion;
    int metadataVersion;
};

std::optional<PatchIdentity> ReadPatchReceipt(const std::wstring& assembly);
