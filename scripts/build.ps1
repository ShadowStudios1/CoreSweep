param(
    [switch]$Run,
    [switch]$Publish,
    [switch]$Installer,
    [switch]$Smoke,
    [switch]$Clean,
    [switch]$FrameworkDependent,
    [switch]$SkipUiInstall
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$UiDir = Join-Path $Root "src\CoreSweep.UI"
$AppDir = Join-Path $Root "src\CoreSweep.App"
$SetupDir = Join-Path $Root "src\CoreSweep.Setup"
$WwwRoot = Join-Path $AppDir "wwwroot"

function Remove-SafePath([string]$p) {
    if (-not (Test-Path -LiteralPath $p)) { return }
    $resolved = (Resolve-Path -LiteralPath $p).ProviderPath
    $prefix = [System.IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove a path outside the repository: $resolved"
    }
    for ($segment = $resolved; $segment.Length -ge $prefix.Length; $segment = Split-Path -Parent $segment) {
        if ((Get-Item -Force -LiteralPath $segment).Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            throw "Refusing to remove a linked output: $segment"
        }
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}

$IntermediatePaths = @(
    (Join-Path $Root "artifacts\payload"),
    (Join-Path $Root "artifacts\setup"),
    (Join-Path $Root "artifacts\CoreSweep-payload.zip"),
    (Join-Path $Root "tests\CoreSweep.Bench\bin"),
    (Join-Path $Root "tests\CoreSweep.Bench\obj"),
    (Join-Path $Root "tests\CoreSweep.PackageCheck\bin"),
    (Join-Path $Root "tests\CoreSweep.PackageCheck\obj"),
    (Join-Path $Root "tests\CoreSweep.Smoke\bin"),
    (Join-Path $Root "tests\CoreSweep.Smoke\obj"),
    (Join-Path $UiDir "dist"),
    $WwwRoot,
    (Join-Path $Root "src\CoreSweep.Core\bin"),
    (Join-Path $Root "src\CoreSweep.Core\obj"),
    (Join-Path $AppDir "bin"),
    (Join-Path $AppDir "obj"),
    (Join-Path $SetupDir "bin"),
    (Join-Path $SetupDir "obj"),
    (Join-Path $Root "tests\CoreSweep.Tests\bin"),
    (Join-Path $Root "tests\CoreSweep.Tests\obj")
)

Write-Host "[0/5] Removing stale intermediate build directories..." -ForegroundColor DarkGray
foreach ($stale in $IntermediatePaths) {
    Remove-SafePath $stale
}

if ($Clean) {
    Remove-SafePath (Join-Path $Root "publish\win-x64")
    Remove-SafePath (Join-Path $Root "release\CoreSweep-Setup.exe")
    Remove-SafePath (Join-Path $Root "release\SHA256SUMS.txt")
    Remove-SafePath (Join-Path $Root "release\CoreSweep-Portable-win-x64.zip")
    Write-Host "Clean complete." -ForegroundColor Green
    exit 0
}

Write-Host "[1/5] Building CoreSweep UI (Vite + React + Tailwind v4)..." -ForegroundColor Cyan
Push-Location $UiDir
try {
    if (-not $SkipUiInstall -and -not (Test-Path "node_modules")) {
        npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw "npm install failed with exit code $LASTEXITCODE" }
    }
    npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed with exit code $LASTEXITCODE" }
} finally {
    Pop-Location
}

Write-Host "[2/5] Syncing UI bundle to App wwwroot..." -ForegroundColor Cyan
Remove-SafePath $WwwRoot
Copy-Item (Join-Path $UiDir "dist") $WwwRoot -Recurse -Force

Write-Host "[3/5] Running unit tests..." -ForegroundColor Cyan
dotnet test (Join-Path $Root "CoreSweep.slnx") -c Release
if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
if ($Smoke) {
    Push-Location $Root
    try {
        dotnet run -c Release --project tests\CoreSweep.Smoke
        if ($LASTEXITCODE -ne 0) { throw "Desktop smoke test failed" }
    } finally {
        Pop-Location
    }
}

$selfContainedFlag = if ($FrameworkDependent) { "false" } else { "true" }

if ($Installer) {
    Write-Host "[4/5] Packaging CoreSweep application payload..." -ForegroundColor Cyan
    $stageDir = Join-Path $Root "publish\win-x64"
    Remove-SafePath $stageDir
    $candidate = Join-Path $Root "artifacts\setup"
    $payloadZip = Join-Path $Root "artifacts\CoreSweep-payload.zip"
    $releaseDir = Join-Path $Root "release"
    New-Item -ItemType Directory -Force -Path $stageDir, $releaseDir, $candidate | Out-Null

    dotnet publish (Join-Path $AppDir "CoreSweep.App.csproj") `
        -c Release -r win-x64 --self-contained $selfContainedFlag -p:DebugType=None -p:DebugSymbols=false -o $stageDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (CoreSweep.App) failed with exit code $LASTEXITCODE" }

    dotnet publish (Join-Path $Root "src\CoreSweep.Tray\CoreSweep.Tray.csproj") `
        -c Release -r win-x64 --self-contained $selfContainedFlag -p:DebugType=None -p:DebugSymbols=false -o $stageDir
    if ($LASTEXITCODE -ne 0) { throw "Could not build the notification-area app." }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host "[5/5] Building standalone CoreSweep-Setup.exe installer..." -ForegroundColor Cyan
    dotnet publish (Join-Path $SetupDir "CoreSweep.Setup.csproj") `
        -c Release -r win-x64 --self-contained $selfContainedFlag `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:PayloadZipPath="$payloadZip" -o $candidate
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (CoreSweep.Setup) failed with exit code $LASTEXITCODE" }

    # Verify the staged build before retiring a previous setup.
    $setupExe = Join-Path $releaseDir "CoreSweep-Setup.exe"
    $newExe = Join-Path $candidate "CoreSweep-Setup.exe"
    $appExe = Join-Path $stageDir "CoreSweep.exe"
    $setupInfo = Get-Item -LiteralPath $newExe
    if ($setupInfo.Length -lt (Get-Item -LiteralPath $payloadZip).Length -or
        $setupInfo.VersionInfo.FileVersion -ne (Get-Item -LiteralPath $appExe).VersionInfo.FileVersion) {
        throw "Missing payload or inconsistent version."
    }
    $bundleDll = Join-Path $SetupDir "obj\Release\net10.0-windows\win-x64\CoreSweep-Setup.dll"
    dotnet run -c Release --project (Join-Path $Root "tests\CoreSweep.PackageCheck") -- $bundleDll $stageDir $newExe
    if ($LASTEXITCODE -ne 0) { throw "Embedded application payload verification failed" }
    if (Test-Path -LiteralPath $setupExe) {
        [System.IO.File]::Replace($newExe, $setupExe, (Join-Path $candidate "previous.exe"))
    } else {
        Move-Item -LiteralPath $newExe -Destination $setupExe
    }
    # The verified embedded payload is also the portable distribution.
    $portable = Join-Path $releaseDir "CoreSweep-Portable-win-x64.zip"
    if (Test-Path -LiteralPath $portable) {
        [System.IO.File]::Replace($payloadZip, $portable, (Join-Path $candidate "previous.zip"))
    } else {
        Move-Item -LiteralPath $payloadZip -Destination $portable
    }
    $sums = foreach ($file in @($setupExe, $portable)) {
        $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $([System.IO.Path]::GetFileName($file))"
    }
    Set-Content -LiteralPath (Join-Path $releaseDir "SHA256SUMS.txt") -Value $sums -Encoding ASCII
    foreach ($p in $IntermediatePaths) {
        Remove-SafePath $p
    }
    & (Join-Path $Root 'scripts/winget.ps1') -Directory $releaseDir -Version ([version](Get-Item -LiteralPath $setupExe).VersionInfo.FileVersion).ToString(3)
    Write-Host "Modern installer built: $setupExe" -ForegroundColor Green
    if ($Run) {
        Start-Process $setupExe
    }
} elseif ($Publish) {
    Write-Host "[4/5] Publishing portable CoreSweep build..." -ForegroundColor Cyan
    $OutDir = Join-Path $Root "publish\win-x64"
    Remove-SafePath $OutDir
    dotnet publish (Join-Path $AppDir "CoreSweep.App.csproj") -c Release -r win-x64 --self-contained $selfContainedFlag -o $OutDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
    Write-Host "Published to: $OutDir" -ForegroundColor Green
} else {
    Write-Host "[4/5] Building CoreSweep desktop host..." -ForegroundColor Cyan
    dotnet build (Join-Path $AppDir "CoreSweep.App.csproj") -c Release
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }
}

if ($Run -and -not $Installer) {
    $Exe = if ($Publish) {
        Join-Path $Root "publish\win-x64\CoreSweep.exe"
    } else {
        Join-Path $AppDir "bin\Release\net10.0-windows\CoreSweep.exe"
    }
    Write-Host "Launching $Exe..." -ForegroundColor Green
    Start-Process $Exe
}
