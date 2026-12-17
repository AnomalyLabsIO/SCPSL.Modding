# SCPSL.Modding

This repository builds the Windows x64 modding ZIP, including the customized
[MelonLoader fork](https://github.com/AnomalyLabsIO/MelonLoader/tree/Standalone).
The launcher links against an import stub. The installed game provides UnityPlayer.dll
and the game data. Building the package requires neither Unity nor a game installation.

## Build locally

Use PowerShell 7, the .NET 10 SDK and Visual Studio Build Tools with Desktop development
with C++ and a Windows SDK. The first restore needs NuGet.org and the BepInEx feed.

Clone both repositories into the same parent directory.

```powershell
git clone https://github.com/AnomalyLabsIO/SCPSL.Modding.git
git clone --branch Standalone https://github.com/AnomalyLabsIO/MelonLoader.git
cd SCPSL.Modding
./package.ps1
```

The script builds the launcher, publishes the three NativeAOT projects, builds the
sibling loader, verifies required ZIP entries and prints the SHA-256 of
`build/SCPSL.Modding.win-x64.zip`. For a different checkout, pass
`-MelonLoaderRoot <path-to-loader-repository>`. Local builds use that working tree,
including uncommitted edits. Open `SCPSL.Modding.sln` for launcher development.

Keep the version resource headers and import stub with the launcher. When updating
the Unity reference project, export to a separate folder and review changes before
bringing them into this repository.

## CI

GitHub Actions runs the same script on Windows for pushes, pull requests and manual
runs. It checks out the exact loader commit stored in `MelonLoader.version` and
uploads the ZIP as a workflow artifact. To update the pin, make the tested loader
commit available on the fork first, then run this from SCPSL.Modding and commit
the updated pin.

```powershell
git -C ../MelonLoader rev-parse Standalone | Set-Content -Encoding ascii MelonLoader.version
```

## Verify a game copy

Extract the ZIP into a separate, clean copy of the matching game. Keep the original
executable and GameAssembly.dll for recovery. The first launch generates interop
assemblies. Check `MelonLoader/Latest.log` for the compatibility layer and modded flag.
The `tests/MenuSmoke` mod can verify main menu callbacks on a subsequent launch.
It is excluded from the package.

`SCPSL.FastResources.exe apply` enables automatic asset refresh on that copy.
Use `status` to inspect it and `restore` to undo the changes. Asset changes affect
all launch modes.
