#pragma once

#include <optional>
#include <string>

struct PatchIdentity
{
    int metadataVersion;
};

std::optional<PatchIdentity> ReadPatchReceipt(const std::wstring& assembly);
