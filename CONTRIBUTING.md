# Contributing to CoreSweep

Thank you for helping make CoreSweep faster, safer, and smarter for the Windows developer and power-user community!

## Prerequisites

- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Node.js 22](https://nodejs.org/) with npm
- Microsoft Edge WebView2 Runtime (pre-installed on Windows 11)

## Development Workflow

```powershell
# 1. Install UI dependencies and build the frontend bundle
cd src/CoreSweep.UI
npm ci
npm run build

# 2. Build & run unit tests from repository root
cd ../..
dotnet test CoreSweep.slnx

# 3. Build and launch the desktop app with the caller's access level
./scripts/build.ps1 -Run

# 4. Run the desktop smoke test and package the installer
./scripts/build.ps1 -Installer -Smoke
```

## Safety Rules for Pull Requests

1. **Never bypass `SafetyGuard`** — all delete paths must pass `SafetyGuard.ValidateDeletionTarget(...)`.
2. **Every new analyzer rule must be system-aware** — verify live registry/manifest/process state rather than deleting static guesses blindly.
3. **Add unit tests** in `tests/CoreSweep.Tests` for any new analyzer heuristic or safety rule.
4. **Respect `prefers-reduced-motion`** and accessible contrast in `src/CoreSweep.UI`.
