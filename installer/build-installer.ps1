param(
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\VioletToolBox.csproj"
$publishDir = Join-Path $root "dist\publish"
$installerDir = Join-Path $root "dist\installer"
$script = Join-Path $PSScriptRoot "VioletToolBox.iss"

$isccCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "ISCC.exe not found. Install Inno Setup 6 first."
}

if (Get-Process VioletToolBox -ErrorAction SilentlyContinue) {
    throw "VioletToolBox is running. Close it before publishing so the executable is not locked."
}

if (-not $SkipPublish) {
    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
    & dotnet publish $project -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false `
        -p:SatelliteResourceLanguages=zh-Hans -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    # Drop files that are not used by the running application. This keeps the
    # installer focused on the runtime payload instead of shipping docs, PDBs,
    # designer assemblies, debugger support, or unused vendor scripts.
    $runtimeOnlyExcludes = @(
        "*.pdb",
        "*.xml",
        "createdump.exe",
        "mscordaccore*.dll",
        "mscordbi.dll",
        "Microsoft.DiaSymReader.Native.amd64.dll",
        "System.Windows.Forms.Design.dll",
        "System.Windows.Forms.Design.Editors.dll"
    )
    foreach ($pattern in $runtimeOnlyExcludes) {
        Get-ChildItem -Path $publishDir -Recurse -File -Filter $pattern |
            Remove-Item -Force
    }

    $vendorOnlyExcludes = @(
        "platform-tools\source.properties",
        "platform-tools\CMD.bat",
        "platform-tools\ECHOC.exe",
        "platform-tools\open_a_terminal_here.bat",
        "platform-tools\scrcpy-console.bat",
        "platform-tools\scrcpy-noconsole.vbs",
        "exe\check.com",
        "exe\fix_usb3.bat"
    )
    foreach ($relative in $vendorOnlyExcludes) {
        $target = Join-Path $publishDir $relative
        if (Test-Path -LiteralPath $target) {
            Remove-Item -LiteralPath $target -Force
        }
    }

    foreach ($locale in @("ru", "ja", "ko", "de", "pl", "fr", "it", "es", "pt-BR", "cs", "tr", "zh-Hant")) {
        $target = Join-Path $publishDir $locale
        if (Test-Path -LiteralPath $target) {
            Remove-Item -LiteralPath $target -Recurse -Force
        }
    }
}

New-Item -ItemType Directory -Force -Path $installerDir | Out-Null
& $iscc "/Qp" $script
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compilation failed with exit code $LASTEXITCODE"
}

$setup = Get-ChildItem $installerDir -Filter "VioletToolBox-*-x64-Setup.exe" |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $setup) {
    throw "Setup executable was not produced."
}
"Setup: $($setup.FullName)"
"Size : {0:N1} MB" -f ($setup.Length / 1MB)
