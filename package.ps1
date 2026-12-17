#requires -Version 7.0
<#
Build the Windows x64 modding ZIP with Visual Studio C++ tools and the .NET 10 SDK.
Extract the archive at the root of a separate SCP:SL installation. Keep the
original SCPSL.exe and GameAssembly.dll for recovery before starting the game.
SCPSL.FastResources.exe apply opts this copy into automatic refresh after
compatible asset updates. Restore disables it. Both affect all launch modes.
#>
param([string]$MelonLoaderRoot = "$PSScriptRoot\..\MelonLoader")

$ErrorActionPreference = 'Stop'
$loader = (Resolve-Path -LiteralPath "$MelonLoaderRoot\MelonLoader.sln").Path
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'Visual Studio with the x64 C++ tools is required.' }

function Invoke-BuildStep([string]$program, [string[]]$arguments) {
    & $program @arguments
    if ($LASTEXITCODE) { throw "$program failed with exit code $LASTEXITCODE" }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $build = "$PSScriptRoot\build"
    $output = "$build\SCPSL.Modding.win-x64.zip"
    $stage = "$build\package\$([guid]::NewGuid().ToString('N'))"
    $runtime = "$stage\MelonLoader"
    $native = "$build\publish\win-x64"

    # Link against the import library only. The game supplies UnityPlayer.dll.
    foreach ($project in 'UnityPlayerStub', 'SCPSL') {
        Invoke-BuildStep $msbuild @("$project\$project.vcxproj", '/nologo', '/v:minimal',
            '/p:Configuration=Release', '/p:Platform=x64', "/p:SolutionDir=$PSScriptRoot/")
    }
    foreach ($project in 'SCPSL.Modding.Core', 'SCPSL.Modding.Patch', 'SCPSL.FastResources') {
        Invoke-BuildStep dotnet @('publish', "$project\$project.csproj", '-c', 'Release',
            '-r', 'win-x64', '-o', $native, '--nologo')
    }
    # A fresh loader output prevents logs, generated assemblies or old binaries
    # from a developer's installation from entering the release.
    Invoke-BuildStep dotnet @('build', $loader, '-c', 'Release', '-p:Platform=x64',
        "-p:MLOutDir=$stage", '--nologo', '-v:q')

    Copy-Item -LiteralPath "$build\bin\x64\Release\SCPSL.exe", "$native\SCPSL.Modding.Core.dll",
        "$native\SCPSL.Modding.Patch.dll", "$native\SCPSL.FastResources.exe" -Destination $stage
    Copy-Item -LiteralPath 'SCPSL.Modding.Patch\ModPatch.LICENSE.txt' -Destination "$runtime\Documentation"
    Copy-Item -LiteralPath 'SCPSL.Modding.Patch\ModPatch\licenses\Il2CppDumper\LICENSE.txt' -Destination "$runtime\Documentation\Il2CppDumper.LICENSE.txt"
    $zip = [IO.Compression.ZipFile]::Open("$stage.zip", 'Create')
    try {
        $files = Get-ChildItem -File -Path "$stage\SCPSL.*", "$runtime\net6\*", "$runtime\Documentation\*",
            "$runtime\Dependencies\CompatibilityLayers\Northwood_SCPSL_Il2Cpp.*",
            "$runtime\Dependencies\SupportModules\Il2Cpp.*", "$runtime\Dependencies\Il2CppAssemblyGenerator\*"
        foreach ($file in $files) {
            if ($file.Extension -in '.pdb', '.mdb') { continue }
            $entry = [IO.Path]::GetRelativePath($stage, $file.FullName).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry,
                [IO.Compression.CompressionLevel]::SmallestSize)
        }
    }
    finally { $zip.Dispose() }

    # Verify the archive itself before replacing the last successful package.
    $archive = [IO.Compression.ZipFile]::OpenRead("$stage.zip")
    try {
        $generator = 'MelonLoader/Dependencies/Il2CppAssemblyGenerator/Il2CppAssemblyGenerator'
        $required = @(
            'SCPSL.exe', 'SCPSL.Modding.Core.dll', 'SCPSL.Modding.Patch.dll', 'SCPSL.FastResources.exe'
            'MelonLoader/net6/MelonLoader.Bootstrap.dll', 'MelonLoader/net6/MelonLoader.dll'
            'MelonLoader/net6/MelonLoader.NativeHost.dll', 'MelonLoader/net6/MelonLoader.runtimeconfig.json'
            'MelonLoader/net6/Il2CppInterop.Runtime.dll', 'MelonLoader/net6/MonoMod.RuntimeDetour.dll'
            'MelonLoader/Dependencies/CompatibilityLayers/Northwood_SCPSL_Il2Cpp.dll'
            'MelonLoader/Dependencies/SupportModules/Il2Cpp.dll'
            "$generator.dll", "$generator.exe", "$generator.runtimeconfig.json", "$generator.deps.json"
            'MelonLoader/Documentation/LICENSE.md', 'MelonLoader/Documentation/NOTICE.txt'
            'MelonLoader/Documentation/ModPatch.LICENSE.txt', 'MelonLoader/Documentation/Il2CppDumper.LICENSE.txt'
        )
        foreach ($path in $required) {
            if (!$archive.GetEntry($path).Length) { throw "Missing or empty ZIP entry: $path" }
        }
    }
    finally { $archive.Dispose() }
    [IO.File]::Move("$stage.zip", $output, $true)
    Get-FileHash -LiteralPath $output | Format-List Path, Hash
}
finally { Pop-Location }
