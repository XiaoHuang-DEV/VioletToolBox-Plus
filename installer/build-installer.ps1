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

$forbiddenRepoDirs = @(
    "src",
    "frontend",
    "tests",
    "docs",
    "installer",
    ".git",
    ".github",
    "node_modules"
)

# Qualcomm's fh_loader/QSaharaServer (EDL) and Neko/NDM (download zone) carry no
# redistribution grant, so the installer never ships them even when a developer
# keeps a local copy for testing. Assert-CleanPublishPayload re-checks the result.
$proprietaryToolPaths = @(
    "Tools\fh_loader.exe",
    "Tools\QSaharaServer.exe",
    "exe\Neko.exe",
    "exe\NDM.exe",
    "Neko.exe",
    "NDM.exe"
)

$forbiddenFilePatterns = @(
    "*.pdb",
    "*.xml",
    "*.cs",
    "*.csproj",
    "*.sln",
    "*.map",
    "*.lib",
    "*.exp",
    "*.ilk",
    "*.user",
    "*.suo",
    "*.md",
    "*.pem",
    "*.pk8",
    "*.key"
)

function Assert-CleanPublishPayload {
    param([Parameter(Mandatory = $true)][string]$Path)

    $violations = [System.Collections.Generic.List[string]]::new()

    foreach ($dir in $forbiddenRepoDirs) {
        if (Test-Path -LiteralPath (Join-Path $Path $dir)) {
            $violations.Add("repository directory: $dir")
        }
    }

    foreach ($pattern in $forbiddenFilePatterns) {
        Get-ChildItem -LiteralPath $Path -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue |
            ForEach-Object { $violations.Add("forbidden file: $($_.FullName.Substring($Path.Length + 1))") }
    }

    # Private key material must never reach the payload: the AVB test keys live in the
    # test fixtures, not in the shipped runtime. The content scan covers renamed keys and
    # stays limited to small text-like files so the check does not walk every binary.
    $keyMarker = "PRIVATE KEY-----"
    $textLikeExtensions = @(".pem", ".key", ".pk8", ".p8", ".txt", ".json", ".config", ".ini", ".xml", ".bat", ".cmd", ".ps1", "")
    Get-ChildItem -LiteralPath $Path -Recurse -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Length -lt 512KB -and $textLikeExtensions -contains $_.Extension.ToLowerInvariant() } |
        ForEach-Object {
            if (Select-String -LiteralPath $_.FullName -SimpleMatch $keyMarker -Quiet -ErrorAction SilentlyContinue) {
                $violations.Add("private key material: $($_.FullName.Substring($Path.Length + 1))")
            }
        }

    foreach ($relative in $proprietaryToolPaths) {
        if (Test-Path -LiteralPath (Join-Path $Path $relative)) {
            $violations.Add("proprietary tool: $relative")
        }
    }

    $requiredRuntimeFiles = @(
        "VioletToolBox.exe",
        "VioletToolBox.dll",
        "VioletToolBox.Core.dll",
        "WebUIDist\index.html",
        "platform-tools\adb.exe",
        "Tools\lsusb.exe",
        "Version.json"
    )
    foreach ($relative in $requiredRuntimeFiles) {
        if (-not (Test-Path -LiteralPath (Join-Path $Path $relative))) {
            $violations.Add("missing runtime file: $relative")
        }
    }

    if ($violations.Count -gt 0) {
        throw ("Publish payload is not release-clean:`n - " + ($violations -join "`n - "))
    }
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
}

if (-not (Test-Path -LiteralPath $publishDir)) {
    throw "Publish directory not found: $publishDir. Run without -SkipPublish to create it."
}

# Prune a reused publish directory as well, so -SkipPublish cannot ship a
# stale or contaminated payload from an earlier manual build.
$runtimeOnlyExcludes = @(
    "*.pdb",
    "*.xml",
    "*.cs",
    "*.csproj",
    "*.sln",
    "*.map",
    "*.lib",
    "*.exp",
    "*.ilk",
    "*.user",
    "*.suo",
    "*.md",
    "createdump.exe",
    "mscordaccore*.dll",
    "mscordbi.dll",
    "Microsoft.DiaSymReader.Native.amd64.dll",
    "System.Windows.Forms.Design.dll",
    "System.Windows.Forms.Design.Editors.dll"
)
foreach ($pattern in $runtimeOnlyExcludes) {
    Get-ChildItem -Path $publishDir -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue |
        Remove-Item -Force
}

# Never ship repository directories if a publish destination is mis-pointed.
foreach ($dir in $forbiddenRepoDirs) {
    $target = Join-Path $publishDir $dir
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}

# x64 only; native WebView2 loaders for other architectures are dead weight.
foreach ($relative in @("runtimes\win-x86", "runtimes\win-arm64", "runtimes\win-arm")) {
    $target = Join-Path $publishDir $relative
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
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
) + $proprietaryToolPaths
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

Assert-CleanPublishPayload -Path $publishDir

New-Item -ItemType Directory -Force -Path $installerDir | Out-Null
Get-ChildItem $installerDir -Filter "VioletToolBox-*-x64-Setup.exe" -File -ErrorAction SilentlyContinue |
    Remove-Item -Force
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

$payloadFiles = @(Get-ChildItem -LiteralPath $publishDir -Recurse -File)
"Payload: {0} files, {1:N1} MB" -f $payloadFiles.Count, (($payloadFiles | Measure-Object Length -Sum).Sum / 1MB)
"Setup: $($setup.FullName)"
"Size : {0:N1} MB" -f ($setup.Length / 1MB)

# Checksums cover both the setup executable and the exact runtime payload.
$checksumLines = [System.Collections.Generic.List[string]]::new()
$setupHash = (Get-FileHash -Path $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$checksumLines.Add("$setupHash  $($setup.Name)")
foreach ($file in ($payloadFiles | Sort-Object FullName)) {
    $relative = "../publish/" + $file.FullName.Substring($publishDir.Length + 1).Replace('\', '/')
    $hash = (Get-FileHash -Path $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumLines.Add("$hash  $relative")
}
$checksumPath = Join-Path $installerDir "SHA256SUMS.txt"
Set-Content -LiteralPath $checksumPath -Value $checksumLines -Encoding ASCII
"Checksums: $checksumPath"
