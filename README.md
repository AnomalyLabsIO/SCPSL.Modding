# SCPSL.Modding

The [rolling snapshot](https://github.com/AnomalyLabsIO/SCPSL.Modding/releases/tag/snapshot-latest)
offers two Windows x64 packages. Use ModLaunch to prepare the game and start it.

| Package | Release and local filename | Contents |
| --- | --- | --- |
| Full | `SCPSL.Modding.win-x64.zip` | `SCPSL.exe`, `SCPSL.FastResources.exe` and the `MelonLoader/` runtime for SCP:SL |
| Minimal | `SCPSL.Modding.Minimal.win-x64.zip` | Only `SCPSL.exe` and `SCPSL.FastResources.exe` |

Both ZIPs contain identical executables. The game supplies `UnityPlayer.dll`
and the game data. You can build and run the offline checks without Unity or
a game installation.

## Startup

On an ordinary launch the player reads the neutral `SCPSL_MODPATCH` resource from
`GameAssembly.dll` as data. A missing or invalid receipt, including a version
edit alone, produces a prompt to patch the game and stops startup.

If patching fails, ModLaunch can start the standalone player with
`--skip-patch` for this launch. The player then determines the metadata
layout from the game data and requires the SCP:SL compatibility layer and a
compatible, enabled MelonLoader bootstrap. The bootstrap checks the managed
host and core before initialization, including when `--melonloader.basedir`
selects another installation. The layer applies the required offline changes
in memory before plugins load. Failure stops startup.
Minimal alone cannot provide this fallback. Use the full ModLaunch package
with the standalone loader. The next launch retries normal patching.

The player sets `SCPSL_METADATA_VERSION` for Cpp2IL in its own process.
The SCP:SL compatibility layer reads the game version from `GameCore.Version`
before MelonLoader checks plugins and mods. On a patched launch without `MelonLoader/`,
the player starts Unity directly without mods.
Extracting Minimal over Full leaves any existing loader in place.

When `MelonLoader/` is present, the player calls
`MelonLoader/net6/MelonLoader.Bootstrap.dll` before entering Unity. A missing
bootstrap produces an error. MelonLoader can download generator packages and
build interop assemblies on first startup. Its SCP:SL compatibility layer
handles loading screen optimizations. The player never installs patches or
refreshes assets.

The companion launcher changes are described in the
[ModLaunch handoff](handoffs/SCPSL-ModLaunch.md). The
[ModPatch handoff](handoffs/SCPSL-ModPatch.md) describes the existing CLI
and receipt contract. Keep verified originals before installing any files.
The ZIP alone cannot prepare a clean game.

## Build locally

Use PowerShell 7, the .NET 10 SDK, Visual Studio Build Tools with the Desktop
development with C++ workload (C++20), and a Windows SDK with C++/WinRT
headers. The first restore needs NuGet.org.

```powershell
git clone https://github.com/AnomalyLabsIO/SCPSL.Modding.git
cd SCPSL.Modding
./package.ps1
```

The script downloads `MelonLoader.win-x64.zip` and its `.sha256` checksum from
[`standalone-latest`](https://github.com/AnomalyLabsIO/MelonLoader/releases/tag/standalone-latest),
verifies the checksum and logs the loader commit and digest.
It builds the player against the Unity import stub, publishes FastResources with
NativeAOT and selects the .NET 6 runtime, documentation, Northwood compatibility
layer, IL2CPP support module and generator for Full. It verifies both ZIPs
before writing them and their `.sha256` checksums to `build/`.

To test an unpublished loader or reuse a specific build, keep its checksum
beside the ZIP and pass the path directly. This skips the download.

```powershell
./package.ps1 -MelonLoaderBundle ../MelonLoader/Output/MelonLoader.win-x64.zip
```

Open `SCPSL.Modding.sln` for launcher development.

Keep the version resource headers and import stub with the launcher. When updating
the Unity reference project, export to a separate folder and review changes before
bringing them into this repository.

## Verification

After packaging, run the offline checks on Windows with Python 3.11 or later.
The player test checks both archives, compares the executables and starts the
extracted Minimal and Full packages with a Unity stub and temporary PE
resources. The FastResources test uses synthetic audio fixtures. Both work under
`build/`.

```powershell
python -B tests/Player.Integration/verify.py
python -B tests/FastResources.Integration/verify.py build/publish/FastResources/SCPSL.FastResources.exe
```

For a separate prepared game copy, check `MelonLoader/Latest.log` for
generation, the compatibility layer and the modded flag. The optional
`tests/MenuSmoke` mod checks menu callbacks and is excluded from the package.

## CI

GitHub Actions builds and tests both ZIPs on pushes, pull requests and manual
runs. The two downloadable Actions artifacts include `Full` and `Minimal` in
their filenames. Full retains its original filename on releases and local
builds for ModLaunch compatibility.

Successful pushes and manual runs at the tip of `main` in this repository
update the `snapshot-latest` tag and prerelease with both ZIPs and their SHA-256
checksums. The snapshot uses the latest published MelonLoader `Standalone`
bundle. To refresh it after a loader update, run **Build Windows package** on
`main`. The release notes identify the source commits.

Only the publish job has write access. The repository must allow the Actions
token to move `snapshot-latest` and update its prerelease.

## FastResources

Run `SCPSL.FastResources.exe [status|apply|refresh|restore] [game-directory]`.
The defaults are `status` and the directory containing the tool. Close the
game before changing assets. Changes affect all launch modes.

| Command | Behavior |
| --- | --- |
| `status` | Inspect eligible clips and pending changes. |
| `apply` | Enable background loading for eligible clips and save opt-in and undo data in `SCPSL.FastResources.json`. |
| `refresh` | Before launch, refresh only opted-in assets. Return one JSON object on stdout with `enabled` and `preloadWind` booleans. Diagnostics go to stderr. |
| `restore` | Disable refresh and revert owned changes, verifying original asset hashes. |

The launcher should clear inherited `SCPSL_PRELOAD_WIND` and set it to `1`
only on the new player process when refresh succeeds with both flags true.
Direct launches retain applied asset changes but skip automatic refresh.
