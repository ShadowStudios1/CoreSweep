param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
$installer = Join-Path $Directory 'CoreSweep-Setup.exe'
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $installer).Hash
$manifest = Join-Path $Directory 'ShadowStudios.CoreSweep.yaml'
@"
PackageIdentifier: ShadowStudios.CoreSweep
PackageVersion: $Version
PackageLocale: en-US
Publisher: Shadow Studios
PackageName: CoreSweep
PackageUrl: https://github.com/ShadowStudios1/CoreSweep
License: MIT
LicenseUrl: https://github.com/ShadowStudios1/CoreSweep/blob/v$Version/LICENSE
ShortDescription: Explore storage, verify duplicate files and review cleanup options on Windows.
InstallerType: exe
Scope: machine
InstallModes:
  - interactive
UpgradeBehavior: install
Installers:
  - Architecture: x64
    InstallerUrl: https://github.com/ShadowStudios1/CoreSweep/releases/download/v$Version/CoreSweep-Setup.exe
    InstallerSha256: $hash
ManifestType: singleton
ManifestVersion: 1.6.0
"@ | Set-Content -LiteralPath $manifest -Encoding ASCII
