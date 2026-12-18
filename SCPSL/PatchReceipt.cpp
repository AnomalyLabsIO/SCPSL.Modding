#include "PrecompiledHeader.h"
#include "PatchReceipt.h"

#include <cmath>
#include <memory>
#include <roapi.h>
#include <string_view>
#include <winrt/Windows.Data.Json.h>
#include <winrt/Windows.Foundation.Collections.h>

#pragma comment(lib, "windowsapp.lib")

namespace
{
    BOOL CALLBACK CheckLanguage(HMODULE, LPCWSTR, LPCWSTR, WORD language, LONG_PTR context)
    {
        if (language == LANG_NEUTRAL)
            *reinterpret_cast<bool*>(context) = true;
        return TRUE;
    }

    // Load only the PE resource. GameAssembly must not run before the loader.
    std::wstring ReadResource(const std::wstring& assembly)
    {
        const std::unique_ptr<std::remove_pointer_t<HMODULE>, decltype(&FreeLibrary)> image(
            LoadLibraryExW(assembly.c_str(), nullptr, LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE), FreeLibrary);
        if (!image)
            return {};

        // FindResourceEx falls back to localized entries even for language 0.
        constexpr auto name = L"SCPSL_MODPATCH";
        bool neutral = false;
        if (!EnumResourceLanguagesExW(image.get(), RT_RCDATA, name, CheckLanguage,
            reinterpret_cast<LONG_PTR>(&neutral), RESOURCE_ENUM_LN, 0) || !neutral)
            return {};
        const HRSRC entry = FindResourceExW(image.get(), RT_RCDATA, name, LANG_NEUTRAL);
        const DWORD size = entry ? SizeofResource(image.get(), entry) : 0;
        if (!size || size > 1024 * 1024)
            return {};
        const HGLOBAL resource = LoadResource(image.get(), entry);
        const auto data = resource ? static_cast<const char*>(LockResource(resource)) : nullptr;
        if (!data)
            return {};
        std::wstring text(size, L'\0');
        text.resize(MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, data, static_cast<int>(size),
            text.data(), static_cast<int>(size)));
        return text;
    }

    // The SCP:SL compatibility layer expects three decimal byte components.
    bool ValidVersion(std::wstring_view version)
    {
        int dots = 0, digits = 0, value = 0;
        for (const wchar_t c : version)
        {
            if (c == L'.')
            {
                if (!digits || dots == 2)
                    return false;
                ++dots;
                digits = value = 0;
                continue;
            }
            if (c < L'0' || c > L'9' || digits == 3)
                return false;
            ++digits;
            value = value * 10 + (c - L'0');
            if (value > 255)
                return false;
        }
        return dots == 2 && digits != 0;
    }

    bool IsInteger(double value, int minimum)
    {
        return value >= minimum && value <= INT_MAX && std::floor(value) == value;
    }

    // ModLaunch verifies the profile, original hashes and recorded bytes. Here we
    // just need a usable identity and evidence of a configured patch. A version
    // edit alone also produces a schema-1 receipt.
    std::optional<PatchIdentity> Parse(const std::wstring& text)
    {
        using namespace winrt::Windows::Data::Json;
        const auto record = JsonObject::Parse(text);
        const auto version = record.GetNamedString(L"gameVersion");
        const auto metadata = record.GetNamedNumber(L"metadataVersion");
        if (record.GetNamedNumber(L"schemaVersion") != 1 || !ValidVersion(version) || !IsInteger(metadata, 1))
            return {};

        bool configured = false;
        for (const auto& group : record.GetNamedArray(L"patches"))
        {
            const auto method = group.GetObject();
            const auto writes = method.GetNamedArray(L"writes");
            if (method.GetNamedString(L"method").empty() || !writes.Size())
                return {};
            for (const auto& item : writes)
            {
                const auto write = item.GetObject();
                if (write.HasKey(L"source"))
                {
                    const auto source = write.GetNamedString(L"source");
                    if (write.HasKey(L"patchMethodIndex") || (source != L"gameVersionEdit" && source != L"buildTypeOverride"))
                        return {};
                    continue;
                }
                if (!IsInteger(write.GetNamedNumber(L"patchMethodIndex"), 0))
                    return {};
                configured = true;
            }
        }
        if (!configured)
            return {};
        return PatchIdentity{ version.c_str(), static_cast<int>(metadata) };
    }
}

std::optional<PatchIdentity> ReadPatchReceipt(const std::wstring& assembly)
{
    const auto text = ReadResource(assembly);
    if (text.empty())
        return {};

    // Release the JSON objects and balance COM before Unity chooses its apartment.
    const HRESULT status = RoInitialize(RO_INIT_MULTITHREADED);
    if (FAILED(status) && status != RPC_E_CHANGED_MODE)
        return {};
    std::optional<PatchIdentity> result;
    try
    {
        result = Parse(text);
    }
    catch (const winrt::hresult_error&)
    {
        // Malformed JSON or a missing or mistyped required field.
    }
    if (SUCCEEDED(status))
        RoUninitialize();
    return result;
}
