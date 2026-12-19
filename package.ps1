#requires -Version 7.0
<#
Build the Full and Minimal Windows x64 ZIPs with Visual Studio C++ tools and the .NET 10 SDK.
ModLaunch stages the player for ModPatch and installs the bundled runtime.
The player requires a patched GameAssembly.dll. FastResources refresh is
opt-in and runs separately before launch.
#>
param([string]$MelonLoaderBundle)

$ErrorActionPreference = 'Stop'
if ($MelonLoaderBundle) { $MelonLoaderBundle = (Resolve-Path -LiteralPath $MelonLoaderBundle).Path }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'Visual Studio with the x64 C++ tools is required.' }

function Invoke-BuildStep([string]$program, [string[]]$arguments) {
    & $program @arguments
    if ($LASTEXITCODE) { throw "$program failed with exit code $LASTEXITCODE" }
}

function Expand-MelonLoader([string]$bundle, [string]$destination) {
    $name = 'MelonLoader.win-x64.zip'
    $url = "https://github.com/AnomalyLabsIO/MelonLoader/releases/download/standalone-latest/$name"
    $download = !$bundle
    if ($download) { $bundle = "$destination\$name" }

    # A rolling update can briefly serve the ZIP and checksum from different builds.
    for ($attempt = 1; ; $attempt++) {
        try {
            if ($download) {
                Invoke-WebRequest "$url.sha256" -OutFile "$bundle.sha256" -TimeoutSec 60
                Invoke-WebRequest $url -OutFile $bundle -TimeoutSec 180
            }
            $hash = (Get-FileHash -LiteralPath $bundle -Algorithm SHA256).Hash
            if ((Get-Content -LiteralPath "$bundle.sha256" -Raw).Trim() -ne "$hash  $name") {
                throw "Invalid SHA-256 checksum for $name"
            }
            break
        }
        catch {
            if (!$download -or $attempt -ge 3) { throw }
            Write-Warning "Retrying MelonLoader download. $_"
            Start-Sleep -Seconds (2 * $attempt)
        }
    }

    $archive = [IO.Compression.ZipFile]::OpenRead($bundle)
    try {
        Write-Host "MelonLoader SHA-256 $hash"
        if ($archive.Comment -match '^[0-9a-f]{40}$') {
            Write-Host "MelonLoader commit $($archive.Comment)"
            if ($env:GITHUB_OUTPUT) { "loader_commit=$($archive.Comment)" >> $env:GITHUB_OUTPUT }
        }
        [IO.Compression.ZipFileExtensions]::ExtractToDirectory($archive, $destination)
    }
    finally { $archive.Dispose() }
}

function New-PlayerPackage([string]$name, [IO.FileInfo[]]$files, [string[]]$required) {
    $package = "$stage\$name"
    $zip = [IO.Compression.ZipFile]::Open($package, 'Create')
    try {
        if ($env:GITHUB_ACTIONS -eq 'true') {
            if ($env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$') { throw 'Expected a full GitHub commit SHA.' }
            $zip.Comment = $env:GITHUB_SHA
        }
        foreach ($file in $files) {
            if ($file.Extension -in '.pdb', '.mdb') { continue }
            $entry = [IO.Path]::GetRelativePath($stage.FullName, $file.FullName).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $entry,
                [IO.Compression.CompressionLevel]::SmallestSize)
        }
    }
    finally { $zip.Dispose() }

    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        foreach ($path in $required) {
            if (!$archive.GetEntry($path).Length) { throw "Missing or empty ZIP entry in ${name}: $path" }
        }
    }
    finally { $archive.Dispose() }
    $hash = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
    "$hash  $name" | Set-Content -LiteralPath "$package.sha256" -Encoding ascii
    Write-Host "$hash  $name"
}

$build = "$PSScriptRoot\build"
$stage = New-Item -ItemType Directory -Path "$build\package\$([guid]::NewGuid().ToString('N'))"
Push-Location -LiteralPath $PSScriptRoot
try {
    # ModLaunch resolves the Full package and its checksum by this exact name.
    $full = 'SCPSL.Modding.win-x64.zip'
    $minimal = 'SCPSL.Modding.Minimal.win-x64.zip'
    $runtime = "$stage\MelonLoader"
    $native = "$build\publish\FastResources"
    Expand-MelonLoader $MelonLoaderBundle $stage.FullName

    # Link against the import library only. The game supplies UnityPlayer.dll.
    foreach ($project in 'UnityPlayerStub', 'SCPSL') {
        Invoke-BuildStep $msbuild @("$project\$project.vcxproj", '/nologo', '/v:minimal',
            '/p:Configuration=Release', '/p:Platform=x64', "/p:SolutionDir=$PSScriptRoot/")
    }
    Invoke-BuildStep dotnet @('publish', 'SCPSL.FastResources\SCPSL.FastResources.csproj',
        '-c', 'Release', '-r', 'win-x64', '-o', $native, '--nologo')

    $executables = Copy-Item -LiteralPath "$build\bin\x64\Release\SCPSL.exe", "$native\SCPSL.FastResources.exe" -Destination $stage -PassThru
    $loader = Get-ChildItem -File -Path "$runtime\net6\*", "$runtime\Documentation\*",
        "$runtime\Dependencies\CompatibilityLayers\Northwood_SCPSL_Il2Cpp.*",
        "$runtime\Dependencies\SupportModules\Il2Cpp.*", "$runtime\Dependencies\Il2CppAssemblyGenerator\*"
    $generator = 'MelonLoader/Dependencies/Il2CppAssemblyGenerator/Il2CppAssemblyGenerator'
    $requiredLoader = @(
        'MelonLoader/net6/MelonLoader.Bootstrap.dll', 'MelonLoader/net6/MelonLoader.dll'
        'MelonLoader/net6/MelonLoader.NativeHost.dll', 'MelonLoader/net6/MelonLoader.runtimeconfig.json'
        'MelonLoader/net6/Il2CppInterop.Runtime.dll', 'MelonLoader/net6/MonoMod.RuntimeDetour.dll'
        'MelonLoader/Dependencies/CompatibilityLayers/Northwood_SCPSL_Il2Cpp.dll'
        'MelonLoader/Dependencies/SupportModules/Il2Cpp.dll'
        "$generator.dll", "$generator.exe", "$generator.runtimeconfig.json", "$generator.deps.json"
        'MelonLoader/Documentation/LICENSE.md', 'MelonLoader/Documentation/NOTICE.txt'
    )
    New-PlayerPackage $minimal $executables $executables.Name
    New-PlayerPackage $full ($executables + $loader) ($executables.Name + $requiredLoader)

    # Verify both variants before replacing either previous build.
    foreach ($file in $full, "$full.sha256", $minimal, "$minimal.sha256") {
        [IO.File]::Move("$stage\$file", "$build\$file", $true)
    }
}
finally {
    Pop-Location
    if ($stage.Parent.FullName -eq "$build\package") { Remove-Item -LiteralPath $stage.FullName -Recurse -Force }
}
