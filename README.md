<p align="center">
  <img src="src/CoreSweep.UI/public/coresweep-icon.png" width="96" height="96" alt="CoreSweep logo" />
</p>

# CoreSweep

**Open-source NTFS `$MFT`-powered deep storage explorer & system-aware Windows cleaner.**

CoreSweep scans an entire NTFS SSD in seconds by reading the Master File Table (`$MFT`) directly via elevated Win32 volume handles—giving you an instant full-drive storage tree first, followed by intelligent, system-aware cleanup recommendations protected by a 4-layer safety guard.

---

## Key Capabilities

- **NTFS `$MFT` Direct Scanner (with Parallel Win32 Fallback):**
  - Parses raw `$MFT` binary records in 8 MB sequential chunks using `ArrayPool<byte>` and compact flat arrays—scanning 1M+ records dramatically faster than Windows File Explorer.
  - Handles compressed/sparse files, extension records (`$ATTRIBUTE_LIST`), OneDrive Files On-Demand cloud placeholders (`0 B` allocated on disk), and NTFS junctions/reparse points safely without double-counting.
  - Falls back seamlessly to a multi-threaded Win32 `FindFirstFileExW` (`FIND_FIRST_EX_LARGE_FETCH`) scanner on FAT32/exFAT/ReFS, targeted folders, or non-admin runs.
- **Full Storage Tree, Proportional Treemap, Largest Files & Largest Folders:**
  - Interactive top-consumer treemap blocks for 1-click drill-down, breadcrumb navigation, sortable directory tree, instant search across 1M+ nodes, Top Largest Files inspector, and Top Largest Folders/Subfolders inspector (switchable between **Subfolder Total Size** and **Direct Self-Held Files**).
- **Instant Multi-Core System-Aware Cleanup (Zero Redundant Disk Crawls):**
  - Reuses the in-memory `$MFT` tree across all CPU cores with live animated progress telemetry, native `msi.dll` P/Invoke checks, RAM-backed Browser `IndexedDB` checks, Registry & Store AppX cross-checks, and non-blocking background DISM `WinSxS` servicing analysis.
  - **Windows Installer COM Orphan Detector:** Queries `WindowsInstaller.Installer` (`ProductsEx` / `PatchesEx`) to detect genuinely unreferenced `.msi`/`.msp` files in `C:\Windows\Installer`.
  - **Reboot-Safe Windows Update Awareness:** Checks `RebootRequired` / `RebootPending` flags and automatically blocks/defers update staging cleanup until Windows finishes restarting.
  - **Live DISM & VSS Probes:** Inspects reclaimable `WinSxS` packages (`DISM /AnalyzeComponentStore`) and Shadow Copy usage (`vssadmin`).
  - **Registry & Game Cross-Checking:** Verifies uninstalled apps, IDEs, emulators, and GPU Streamline game caches against Registry Uninstall keys, Store AppX packages, Steam (`libraryfolders.vdf`), and Epic manifests.
  - **Manifest-Verified Dev Artifacts:** Only flags `node_modules`, `.next`, `bin`, `obj`, `target`, `dist`, or `.venv` when paired with real project manifests (`package.json`, `*.csproj`, `Cargo.toml`, `pyvenv.cfg`), plus deduplicates superseded VS Code extensions and broken `.pkg-*` global npm temp folders.
- **4-Layer Safety Guard & Guided Manual Remediation:**
  - Hard-blocks immutable Windows OS folders (`System32`, `WinSxS` direct file writes, `hiberfil.sys`, `pagefile.sys`, junctions), active browser profiles, personal media libraries, game saves, and persistent user exclusions.
  - Only when an item genuinely **cannot** be removed safely/directly (e.g., active browser single-site `IndexedDB` bloat, pending reboot locks, or TrustedInstaller locks), CoreSweep provides a step-by-step **Guided Fixes** panel with direct Windows Settings / Disk Cleanup / Explorer buttons.

---

## Architecture

```text
CoreSweep/
├── src/
│   ├── CoreSweep.Core/       # .NET 10 engine: NTFS $MFT reader, Win32 fallback, SafetyGuard, parallel Analyzer, CleanupEngine
│   ├── CoreSweep.App/        # WPF + WebView2 elevated host (DWM dark frame + zero-port virtual host + JSON-RPC bridge)
│   ├── CoreSweep.Setup/      # Dark-obsidian GUI installer & uninstaller (creates CoreSweep-Setup.exe)
│   └── CoreSweep.UI/         # React 19 + TypeScript + Tailwind v4 + Motion + Phosphor Icons frontend
├── tests/
│   └── CoreSweep.Tests/      # xUnit safety, MFT data-run decoder, analyzer, and deletion tests
└── scripts/
    └── build.ps1             # Builds UI, runs tests, cleans stale builds, and builds app or CoreSweep-Setup.exe
```

---

## Building from Source

### Prerequisites
- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/)
- [Node.js 20+](https://nodejs.org/)
- Microsoft Edge WebView2 Runtime (built into Windows 11)

### Build & Launch

```powershell
# Build UI, run all unit tests, and build CoreSweep.exe
./scripts/build.ps1

# Or build the standalone GUI Windows Installer (release/CoreSweep-Setup.exe)
./scripts/build.ps1 -Installer

# Or build and launch immediately (prompts for UAC Administrator elevation)
./scripts/build.ps1 -Run
```

---

## License

MIT — see [LICENSE](LICENSE).
