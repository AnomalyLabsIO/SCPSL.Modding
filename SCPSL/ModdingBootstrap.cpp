#include "PrecompiledHeader.h"
#include "ModdingBootstrap.h"
#include "PatchReceipt.h"
#include "ParserVersion.h"
#include "ConnectorCaller.h"

#include <cstdint>
#include <cstring>
#include <shellapi.h>
#include <string>
#include <string_view>
#include <vector>
#include <winver.h>

#pragma comment(lib, "user32.lib")
#pragma comment(lib, "version.lib")
#pragma comment(lib, "shell32.lib")

extern "C"
{
    __declspec(dllexport) UINT D3D12SDKVersion = 0;
    __declspec(dllexport) extern const char* D3D12SDKPath = ".\\D3D12\\";
}

namespace
{
    // The Agility SDK package 1.N.x has SDK version N. Read the file resource
    // without loading the runtime. Leave selection to Windows if none is bundled.
    UINT BundledSdkVersion(const std::wstring& file)
    {
        const DWORD size = GetFileVersionInfoSizeW(file.c_str(), nullptr);
        if (!size)
            return 0;
        std::vector<BYTE> info(size);
        void* value = nullptr;
        UINT length = 0;
        if (!GetFileVersionInfoW(file.c_str(), 0, size, info.data()) ||
            !VerQueryValueW(info.data(), L"\\", &value, &length) || length < sizeof(VS_FIXEDFILEINFO))
            return 0;

        const auto& version = *static_cast<const VS_FIXEDFILEINFO*>(value);
        return version.dwSignature == VS_FFI_SIGNATURE && HIWORD(version.dwFileVersionMS) == 1
            ? LOWORD(version.dwFileVersionMS) : 0;
    }

    using BootstrapInitialize = std::int32_t (__cdecl *)(HMODULE bootstrap, HMODULE unityPlayer);
    constexpr std::int32_t BootstrapReady = 0;
    constexpr std::int32_t BootstrapDisabled = 1;

    bool RuntimeFallbackRequested()
    {
        int count = 0;
        const auto args = CommandLineToArgvW(GetCommandLineW(), &count);
        bool requested = false;
        for (int i = 1; args && i < count; ++i)
            if (std::wstring_view(args[i]) == L"--skip-patch")
                requested = true;
        LocalFree(args);
        return requested;
    }

    bool IsFile(const std::wstring& path)
    {
        WIN32_FILE_ATTRIBUTE_DATA info{};
        return GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &info) &&
            !(info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && (info.nFileSizeHigh || info.nFileSizeLow);
    }

    bool ReportFailure(const std::wstring& message)
    {
        OutputDebugStringW((message + L"\n").c_str());
        MessageBoxW(nullptr, message.c_str(), L"SCP: Secret Laboratory - Modding", MB_OK | MB_ICONERROR);
        return false;
    }

    bool ReportWindowsFailure(const wchar_t* operation, const wchar_t* path, DWORD error)
    {
        return ReportFailure(std::wstring(operation) + L" failed (Windows error " +
            std::to_wstring(error) + L").\n" + path);
    }

    // The bootstrap owns callbacks for the lifetime of the process.
    HMODULE LoadBootstrap(const std::wstring& path, BootstrapInitialize& entry)
    {
        const HMODULE module = LoadLibraryExW(path.c_str(), nullptr,
            LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_APPLICATION_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!module)
        {
            ReportWindowsFailure(L"LoadLibraryExW", path.c_str(), GetLastError());
            return nullptr;
        }
        const FARPROC symbol = GetProcAddress(module, "MelonLoader_Initialize");
        if (!symbol)
        {
            ReportFailure(path + L" does not export MelonLoader_Initialize.");
            return nullptr;
        }
        static_assert(sizeof(entry) == sizeof(symbol), "Windows function pointers must match");
        std::memcpy(&entry, &symbol, sizeof(entry));
        return module;
    }
}

bool InitializeModding()
{
    constexpr DWORD maxModulePath = 32768;
    std::wstring path(maxModulePath, L'\0');
    const DWORD length = GetModuleFileNameW(nullptr, &path[0], maxModulePath);
    if (length == 0)
        return ReportWindowsFailure(L"GetModuleFileNameW", L"SCPSL.exe", GetLastError());
    if (length == maxModulePath)
        return ReportWindowsFailure(L"GetModuleFileNameW", L"SCPSL.exe", ERROR_INSUFFICIENT_BUFFER);

    path.resize(length);
    const auto separator = path.find_last_of(L"\\/");
    if (separator == std::wstring::npos)
        return ReportFailure(L"Cannot locate the executable directory for " + path);
    path.resize(separator + 1);
    if (path.compare(0, 4, L"\\\\?\\") != 0)
        path = path.compare(0, 2, L"\\\\") == 0 ? L"\\\\?\\UNC\\" + path.substr(2) : L"\\\\?\\" + path;

    // Direct3D reads the executable's exports on first device creation.
    D3D12SDKVersion = BundledSdkVersion(path + L"D3D12\\D3D12Core.dll");

    const bool fallback = RuntimeFallbackRequested();
    int metadataVersion;
    if (fallback)
    {
        if (!IsFile(path + L"MelonLoader\\Dependencies\\CompatibilityLayers\\Northwood_SCPSL_Il2Cpp.dll"))
            return ReportFailure(L"Offline startup requires the SCP:SL compatibility layer.\n\n"
                L"Please reinstall the full ModLaunch package.");
        if (!IsFile(path + L"GameAssembly.dll"))
            return ReportFailure(L"GameAssembly.dll is missing or empty. Verify the game installation.");
        if (GetModuleHandleW(L"SL-AC.dll"))
            return ReportFailure(L"Offline startup requires the standalone modded player.");
        const auto parser = DetectParserVersion(path + L"SCPSL_Data\\il2cpp_data\\Metadata\\global-metadata.dat");
        if (!parser)
            return ReportFailure(L"Cannot identify the IL2CPP metadata layout for offline startup.");
        metadataVersion = *parser;
    }
    else
    {
        const auto receipt = ReadPatchReceipt(path + L"GameAssembly.dll");
        if (!receipt)
            return ReportFailure(L"GameAssembly.dll is missing a valid SCPSL_MODPATCH record.\n\n"
                L"Please run SCPSL-ModLaunch to patch the game before playing.");
        metadataVersion = receipt->metadataVersion;
    }

    // Cpp2IL may need a different metadata header from the one Unity reads.
    if (!SetEnvironmentVariableW(L"SCPSL_METADATA_VERSION", std::to_wstring(metadataVersion).c_str()))
        return ReportWindowsFailure(L"SetEnvironmentVariableW", L"IL2CPP metadata version", GetLastError());

    path += L"MelonLoader";

    if (GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES)
    {
        const DWORD error = GetLastError();
        if (!fallback && (error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND))
        {
            OutputDebugStringW((L"MelonLoader is absent, starting Unity without mods: " + path + L"\n").c_str());
            return true;
        }
        return ReportWindowsFailure(L"GetFileAttributesW", path.c_str(), error);
    }

    const HMODULE unityPlayer = GetModuleHandleW(L"UnityPlayer.dll");
    if (!unityPlayer)
        return ReportWindowsFailure(L"GetModuleHandleW", L"UnityPlayer.dll", GetLastError());

    path += L"\\net6\\MelonLoader.Bootstrap.dll";
    BootstrapInitialize initialize = nullptr;
    const HMODULE bootstrap = LoadBootstrap(path, initialize);
    if (!bootstrap)
        return false;

    if (fallback)
    {
        // Arm before Unity starts. The bootstrap will not return from il2cpp_init
        // unless the layer, plugin gate and managed initialization all complete.
        using Advance = int (__cdecl *)(int);
        const auto symbol = GetProcAddress(bootstrap, "MelonLoader_OfflineAdvance");
        Advance advance;
        static_assert(sizeof(advance) == sizeof(symbol));
        std::memcpy(&advance, &symbol, sizeof(advance));
        if (!advance || advance(0) != 1)
            return ReportFailure(L"MelonLoader cannot enforce offline startup.\n\n"
                L"Please reinstall the full ModLaunch package.");
    }
    const std::int32_t status = initialize(bootstrap, unityPlayer);
    if (fallback && status == BootstrapDisabled)
        return ReportFailure(L"Offline startup requires MelonLoader. Enable it and remove --no-mods.");
    if (status == BootstrapReady || status == BootstrapDisabled)
        return true;

    return ReportFailure(L"MelonLoader_Initialize returned " + std::to_wstring(status) + L".\n" + path);
}
