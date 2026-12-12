param(
    [switch]$Run,
    [switch]$Publish,
    [switch]$Installer,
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
    if (Test-Path $p) {
        Remove-Item $p -Recurse -Force -ErrorAction SilentlyContinue
    }
}

$IntermediatePaths = @(
    (Join-Path $Root "publish"),
    (Join-Path $Root "artifacts"),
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
foreach ($stale in ($IntermediatePaths + @((Join-Path $Root "release")))) {
    Remove-SafePath $stale
}

if ($Clean) {
    Write-Host "Clean complete." -ForegroundColor Green
    exit 0
}

Write-Host "[1/5] Building CoreSweep UI (Vite + React + Tailwind v4)..." -ForegroundColor Cyan
Push-Location $UiDir
try {
    if (-not $SkipUiInstall -and -not (Test-Path "node_modules")) {
        npm install --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw "npm install failed with exit code $LASTEXITCODE" }
    }
    npm run build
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

$selfContainedFlag = if ($FrameworkDependent) { "false" } else { "true" }

if ($Installer) {
    Write-Host "[4/5] Packaging CoreSweep application payload..." -ForegroundColor Cyan
    $stageDir = Join-Path $Root "artifacts\payload"
    $payloadZip = Join-Path $Root "artifacts\CoreSweep-payload.zip"
    $releaseDir = Join-Path $Root "release"
    New-Item -ItemType Directory -Force -Path $stageDir, $releaseDir | Out-Null

    dotnet publish (Join-Path $AppDir "CoreSweep.App.csproj") `
        -c Release -r win-x64 --self-contained $selfContainedFlag -o $stageDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (CoreSweep.App) failed with exit code $LASTEXITCODE" }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    Write-Host "[5/5] Building standalone CoreSweep-Setup.exe installer..." -ForegroundColor Cyan
    dotnet publish (Join-Path $SetupDir "CoreSweep.Setup.csproj") `
        -c Release -r win-x64 --self-contained $selfContainedFlag `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:PayloadZipPath="$payloadZip" -o $releaseDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (CoreSweep.Setup) failed with exit code $LASTEXITCODE" }

    # Remove intermediate build/obj/bin/payload directories so repository remains clean alongside release/CoreSweep-Setup.exe
    foreach ($p in $IntermediatePaths) {
        Remove-SafePath $p
    }
    Remove-SafePath (Join-Path $releaseDir "CoreSweep-Setup.pdb")

    $setupExe = Join-Path $releaseDir "CoreSweep-Setup.exe"
    Write-Host "Modern installer built: $setupExe" -ForegroundColor Green
    if ($Run) {
        Start-Process $setupExe
    }
} elseif ($Publish) {
    Write-Host "[4/5] Publishing portable CoreSweep build..." -ForegroundColor Cyan
    $OutDir = Join-Path $Root "publish\win-x64"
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
    Write-Host "Launching $Exe (UAC prompt will request Administrator elevation)..." -ForegroundColor Green
    Start-Process $Exe
}
