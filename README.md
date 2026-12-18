# SCPSL.Modding

This repository builds the Windows x64 player `SCPSL.exe` and the optional
`SCPSL.FastResources.exe` tool. It packages both with the required runtime files
from the [MelonLoader Standalone prerelease](https://github.com/AnomalyLabsIO/MelonLoader/releases/tag/standalone-latest).
The game supplies `UnityPlayer.dll` and the game data. You can build and run
the offline checks without Unity or a game installation.

## Startup

The player requires a copy of the game already prepared by ModPatch. Before
starting MelonLoader it reads the neutral `SCPSL_MODPATCH` resource from
`GameAssembly.dll` as data. A missing or invalid receipt, including a version
edit alone, produces a prompt to patch the game and stops startup.

The player sets `SCPSL_GAME_VERSION` and `SCPSL_METADATA_VERSION` in its own
process, calls `MelonLoader/net6/MelonLoader.Bootstrap.dll` directly and then
enters Unity. MelonLoader can download its generator packages and build interop
assemblies on first startup. Its SCP:SL compatibility layer handles loading
screen optimizations. The player never installs patches or refreshes assets.

The launcher should verify the entire loader package before starting the
game. As before, a missing `MelonLoader/` directory permits a patched copy to
start without mods. An incomplete directory produces a bootstrap error.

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
`standalone-latest`, verifies the checksum and logs the loader commit and digest.
It builds the player against the Unity import stub, publishes FastResources with
NativeAOT and selects the .NET 6 runtime, documentation, Northwood compatibility
layer, IL2CPP support module and generator. It verifies the archive before
replacing `build/SCPSL.Modding.win-x64.zip` and writing its `.sha256` checksum.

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
The player test uses the packaged executable with a Unity stub and temporary
PE resources. The FastResources test uses synthetic audio fixtures. Both work
under `build/`.

```powershell
python -B tests/Player.Integration/verify.py
python -B tests/FastResources.Integration/verify.py build/publish/FastResources/SCPSL.FastResources.exe
```

For a separate prepared game copy, check `MelonLoader/Latest.log` for
generation, the compatibility layer and the modded flag. The optional
`tests/MenuSmoke` mod checks menu callbacks and is excluded from the package.

## CI

GitHub Actions runs the same script on Windows for pushes, pull requests and
manual runs. Each build uses the latest published `Standalone` bundle and checks
the player and FastResources before uploading the ZIP and checksum. To pick up
a new loader without changing this repository, run **Build Windows package**
from the Actions tab after MelonLoader finishes publishing.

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
