<p align="center">
  <img src="src/CoreSweep.UI/public/coresweep-icon.png" width="88" height="88" alt="CoreSweep" />
</p>

<h1 align="center">CoreSweep</h1>
<p align="center"><strong>Map your disk, verify duplicates and preview cleanup on Windows.</strong></p>
<p align="center">
  <a href="#install-or-update">Install or update</a> &nbsp;·&nbsp;
  <a href="#take-a-tour">Screenshots</a> &nbsp;·&nbsp;
  <a href="ROADMAP.md">Roadmap</a> &nbsp;·&nbsp;
  <a href="#performance">Benchmarks</a> &nbsp;·&nbsp;
  <a href="#build-from-source">Build</a> &nbsp;·&nbsp;
  <a href="LICENSE">MIT license</a>
</p>

![CoreSweep overview showing file types, age bands, cleanup estimates and possible copies](docs/images/overview.png)

CoreSweep 3.2.1 helps you see what uses space and choose what to remove. Scan a drive or folder for cleanup suggestions, or open Cache cleaner to check supported apps without a drive scan. Search, charts and cleanup suggestions share the local scan index.

## Install or update

**Windows 10 or 11, x64** · The self-contained build includes .NET. The interface uses the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).

- **Install** by running `CoreSweep-Setup.exe` from a trusted build. Setup requests administrator access for the machine-wide installation.
- **Update or repair** by running the new setup from outside the installation folder. Setup detects an existing installation, stages files and keeps backups during replacement. Exclusions and cleanup history stay in your profile. If you use 2.1.0 or earlier, run the new installer once to get automatic checks.
- **Uninstall** from **Apps → Uninstall CoreSweep…**, from Windows Installed apps or from the Start menu if you installed shortcuts. All four removal options start unchecked. You can separately erase saved snapshots, settings and exclusions, history and activity records, or downloaded updates. Profile choices apply to the account shown. Files held in Recovery are always kept. Restore them before uninstalling if you need them.
- **Run portable** by extracting the entire ZIP. For isolated preferences, create an empty `portable.flag` next to `CoreSweep.exe` before opening it. Keep the `UserData` folder when upgrading. It includes held files. Isolated mode starts with automatic updates off.
- **Administrator access is required at launch.** Open the shortcut or portable executable normally. Approve the Windows prompt if shown. Cancelling stops startup. Direct NTFS scanning is selected by default for eligible whole drives. Individual folders and unsupported drives use parallel folder reads. If you supply another administrator’s credentials, the app uses that account’s profile.

The [releases page](https://github.com/ShadowStudios1/CoreSweep/releases) lists published versions. You can also [build locally](#build-from-source). When a checksum is provided, compare it with `Get-FileHash .\CoreSweep-Setup.exe -Algorithm SHA256`.

### Verify and install

The release includes a local WinGet manifest. With local manifests enabled, use `winget install --manifest .\ShadowStudios.CoreSweep.yaml --interactive`. Setup requires interaction. The manifest is distributed through GitHub Releases.

To verify a published installer against GitHub Actions build provenance, run `gh attestation verify .\CoreSweep-Setup.exe --repo ShadowStudios1/CoreSweep`. This is separate from Windows Authenticode signing.

### Automatic updates

Open **Updates** at the bottom of the sidebar to see the last check, turn automatic checks on or off, or choose **Check now**. CoreSweep checks the latest stable GitHub release 30 seconds after launch and every six hours while open. Closing the app stops the timer. No Windows service or scheduled task is installed.

When a newer release is available, CoreSweep downloads Setup, checks its size, SHA-256 digest, product and version, then opens the installer after active scans and cleanup operations finish. Windows may ask for administrator approval. CoreSweep closes automatically after Setup starts. Choose **Update CoreSweep** to apply it. Setup also requests a graceful shutdown from previous versions in the installation folder. If you decline the prompt, you can retry from **Updates**.

Setup updates an installed copy. To stay portable, turn off automatic checks and extract the new portable ZIP into a fresh folder.

## Take a tour

### Explore the storage map

Select a segment or tile to enter a folder. Use the up arrow to return. The sunburst shows two levels of the largest entries. The treemap compares the largest 16 siblings. Use Explorer for the full listing.

![Zoomable treemap of the sample Studio folder](docs/images/treemap.png)

**Ctrl+K** opens the command palette. **Appearance** offers three themes, four accents, compact navigation, reduced motion and Hindi navigation labels.

### Verify duplicates and recover files

1. Open **Duplicates** after scanning. Choose a minimum size. Exact matching compares file sizes, the first 64 KiB and complete SHA-256 hashes. Hard-linked copies, protected files and offline content are skipped. A pass considers up to 50,000 eligible files and displays up to 100 groups with 25 files each. Scan a narrower folder if you hit a limit.
2. Compare names, dates, paths and supported image thumbnails. **Name variants** finds related filenames across versions or formats. These matches can contain completely different work and only allow inspection. **Similar images** compares brightness patterns in up to 2,000 JPEG, BMP and PNG files up to 24 MB each. Adjust the size filter to include smaller photos. These results also require visual review.
3. Choose a keeper. Moving a verified duplicate to **Recovery** rechecks both hashes. Files stay on the same drive as the recovery folder and continue to occupy space. Restore requires the original parent folder and an unoccupied destination.
4. Choose a review date of 7, 30 or 90 days. Nothing expires automatically. Restore or recycle inside Recovery. The installed app keeps held files under %LOCALAPPDATA%\CoreSweep\Recovery even when uninstalling.

### See what changed

Turn on **Save snapshots on this PC** before a scan. Scan the same location again or choose **Refresh**, then open **Snapshots**. Select two scans to compare net size and the largest changes by immediate file, folder or file type. Select a point on the chart to review an earlier scan. Growth can include moved files, new downloads and updates.

![Storage snapshots showing a sample project growing between two scans](docs/images/snapshots.png)

- **Refresh** on a tracked folder reuses unchanged directory listings and rereads changed ones. Closing the app or switching locations ends tracking. CoreSweep falls back to a full read for direct MFT scans, interrupted tracking, incomplete access and low memory. Choose **Full scan** to recheck all entries.
- **Search latest saved scan** finds up to 100 file and folder names from your most recent saved scan, even after a restart. Choose **Open containing folder** to find a result in File Explorer when the drive is connected. Run a new scan before cleaning up.
- **Clear history** removes saved scans and the name index. Saving starts off. Turning it off stops foreground saves. Idle monitoring has its own switch under Activity.

### Scan once, explore in memory

Choose a drive or browse to a folder. The overview groups file sizes by type and time since last modification. Select a type to jump into filtered results. A file’s last write time can be very different from the last time you used it.

![Explorer showing a proportional storage chart, file counts and actions for the sample Studio folder](docs/images/explorer.png)

- Search while typing. Combine a partial name with a minimum size, file type, age or folder filter.
- Rank folders by their entire subtree or by files stored directly inside each folder.
- Inspect possible copies, unfinished downloads and older archives. **Compare contents** reads the two selected local files in 64 KiB blocks and stops at the first difference. Neither file is selected for removal.

### Free up space

Open **Cleanup** and scan the suggested drive or choose another location. Use **Select recommended** when available, or expand a group to pick individual items. Review the names, paths, sizes and removal method before confirming. Keep project files if you’re unsure how to rebuild them.

![Cleanup with grouped choices, selection totals and a review button](docs/images/cleanup.png)

### Keep important files

Open **File protection** and choose a folder to keep it out of cleanup. You can also see which protections are on for browser data, personal files and game saves. Open **Display settings** for larger text, reduced animation and sidebar options.

![File protection showing a folder picker and optional protections](docs/images/protection.png)

### Clear caches by app

Open **Cache cleaner** without a drive scan. Search for an app, select it or expand its folders, then choose **Review cleanup**. Close running apps and refresh the list. Protected browsers may require their own cleanup menu. The Recycle Bin is the default. Empty it later to reclaim the space. Some apps take longer to open while they rebuild caches.

![Cache cleaner with example sizes, app icons, folder controls and a protected app](docs/images/cache.png)

**Apps** and **Cache cleaner** look for high-resolution icons in Windows registrations and local app files and an initial otherwise. Screenshots use sample data. The [supported cache locations](src/CoreSweep.Core/Apps/AppCaches.cs) include Chromium browsers, Firefox, Discord, VS Code and other desktop apps. Only known cache folders with measurable files appear.

### Advanced cleanup

Choose **Advanced** after scanning. Enter a size in GB and select **Suggest a plan**. CoreSweep considers recommended items first, then rebuildable outputs. Within each group it favors older items and looks for a smaller final item that closes the gap. Inspect the projected size, rebuild impact and files before confirming. **Inspect more caches** supports exact folder name lists shared as plain text. These rules can only display matches in the existing index.

| Signal | How CoreSweep uses it |
| --- | --- |
| Project folder and matching manifest | Suggests build outputs and dependencies for review. Check for custom files before rebuilding. |
| Similar name and equal logical length | Offers an optional byte comparison among the largest 2,048 files, with an 8 MiB minimum. |
| Partial download unchanged for 14 days | Suggests checking whether the transfer can resume. |
| Archive or disk image of at least 100 MiB unchanged for 180 days | Surfaces a short list for manual inspection. |
| Installed apps and Windows servicing state | Optional **Windows audit** on the system drive adds platform checks. Elevated audits can run MSI, DISM and shadow copy checks. |

The screenshots show the desktop app scanning temporary sample files. The [smoke test](tests/CoreSweep.Smoke/Program.cs) recreates this collection and captures the interface with WebView2.

> [!IMPORTANT]
> A scan never deletes anything. Cleanup starts with an empty selection. Review the paths, especially project outputs and application data. Eligible selections default to the Recycle Bin. Some operations require permanent deletion, which cannot be undone. The confirmation dialog shows the method before execution.

### Review apps and remove leftovers

Open **Apps** without scanning a drive. Filter by publisher or name, sort by reported size, or choose a review threshold from 30 days to a year. **Suggested** prioritizes larger desktop apps with older recorded launches. The bookmark keeps an app out of suggestions on this device.

![Apps showing launch dates, estimated sizes and review filters with sample data](docs/images/apps.png)

1. Check the publisher and last recorded launch. [Windows UserAssist](https://www.windowsforensics.app/en/artifacts/userassist) records only some launches for your account. **Unknown** means there is no matching record. CoreSweep skips unknown dates, running apps and likely shared components when making suggestions.
2. Choose **Uninstall** to launch a supported registered uninstaller. **Settings** opens Windows Installed apps for other commands, including non-MSI entries in elevated sessions. Store-only apps may be absent from the list. Check with other users before removing an app installed for everyone.
3. Keep CoreSweep open. Finish the uninstaller, then choose **Check & scan leftovers**. If you cancelled, dismiss the review. CoreSweep checks the registration again and looks for exact product folder names in local, roaming, LocalLow, ProgramData and program installation folders.
4. Inspect the paths for profiles, saves and other work. Only selected folders go to the Recycle Bin after a second confirmation. Exclusions still apply. CoreSweep leaves registry keys alone. The app’s own uninstaller controls what it removes.

**Measure** estimates installation, data and cache sizes for one application, with a 100,000-entry cap. Matching uses registered paths and exact product names. Shared or inaccessible roots may be skipped. Check apps to queue individual reviews. **Store apps & move** opens Windows Settings for supported moves and removals.

### Optional background activity

Both switches start off. **Activity** can run a separate process without WebView2 that outlives the main window. It resumes on the next launch after a restart. Disable both options and apply to stop. No login task is installed.

- App activity samples the foreground process every ten seconds while active. Matched application IDs, last seen times, approximate duration and focus sessions stay local. Install changes compare desktop inventories every five minutes. **Stop and clear activity** removes this history.
- Idle scans save a chosen local folder after one minute without input at the selected interval. They share the Snapshots index and replace its last searchable scan. An available NTFS journal checkpoint can skip an unchanged volume on restart. Missing or changed checkpoints require a new scan. Subsequent refreshes use folder change tracking. Clear saved scans separately under **Snapshots**.

### Privacy and limits

The regular scan reads local metadata without starting Storage Sense, Windows Search, Disk Cleanup, DISM or VSS commands. Scanning works offline. Update checks contact GitHub and its release CDN. They send no scan results, app inventory or usage history. The optional Windows audit checks additional local state. Exclusions and recent cleanup history live under `%APPDATA%\CoreSweep`. WebView2 stores its profile under `%LOCALAPPDATA%\CoreSweep`.

Snapshots use a local SQLite database in `%LOCALAPPDATA%\CoreSweep\Snapshots`. It contains up to 90 scan summaries across all locations, the largest 120 immediate entries per snapshot and a single searchable name and path index capped at 256 MiB of pages. It stores no file contents. The interface indicates when a comparison or search is partial.

The index is a snapshot. Windows can delay change events or miss updates through hard links. For a definitive recheck, run a full scan. Inaccessible folders, cloud placeholders, hard links, sparse files and filesystem overhead can make size estimates differ from free-space changes. The folder scanner generally uses file length for ordinary files. Recycling usually frees space only after the bin is emptied. See the [safety policy](SECURITY.md).

## Performance

One local Windows x64 3.0.0 profile run on the dependency tree indexed 13,407 files and 437 folders in **153 ms**, with **35 ms** of analysis. Managed allocation was 2.5 MiB with 2.0 MiB live after collection. Three unchanged refreshes took 49, 46 and 49 ms with 438 listings reused. Seven warm runs gave a median **5.03 ms** to find the top 100 matches for “asset” among one million synthetic file names. These engine figures exclude WebView2, desktop launch and duplicate hashing.

On one Windows x64 run of the 2.2.0 profile command, a project dependency folder with 13,407 files and 437 subfolders took 163 ms to scan. The first refresh reread one directory in 75 ms. Two unchanged refreshes took 53 ms and 49 ms with zero directory listings reread. These are individual observations with the in-memory index active and snapshot saving off. They include a short delay to receive filesystem notifications. They exclude UI rendering and cleanup analysis.

### Earlier 2.0 measurements

One Windows x64 development machine, Release builds, median of seven warm runs. The baseline was commit `557ab7f`. Allocations are managed bytes per operation, separate from retained memory and the WebView2 process.

| Workload | Before | 2.0 | Managed allocations before → after |
| --- | ---: | ---: | ---: |
| Real folder, 13,407 files and 437 directories | 78.57 ms | 39.64 ms | 21.60 MB → 2.28 MB |
| Search `asset` in 1 million synthetic names, return 100 | 70.24 ms | 5.84 ms | 61.75 MB → 32 KB |
| Search for one matching name | 26.65 ms | 10.43 ms | 2.57 KB → 2.03 KB |
| Open 100 rows among 100,000 siblings, fresh sort | 216.20 ms | 62.12 ms | 164.90 MB → 431 KB |
| Repeat the same page with cached ordering | 216.20 ms | 0.05 ms | 164.90 MB → 30 KB |

In a separate read-only system-drive run, standard access indexed **1,005,244 files and 180,542 folders in 22.9 seconds**. Default analysis took **67 ms**. The benchmark process retained about **139 MiB** of managed memory after collection. Disk, file layout, permissions, cache state and hardware affect results. This drive run used the folder engine. Elevated NTFS performance was not measured.

<details>
<summary><strong>How the index works</strong></summary>

1. [Direct NTFS reads](src/CoreSweep.Core/Scanning/NtfsMftScanner.cs) parse MFT records in pooled chunks. [Parallel folder reads](src/CoreSweep.Core/Scanning/FastWin32Scanner.cs) use buffered directory enumeration and publish small batches.
2. [Fixed-size pages](src/CoreSweep.Core/Scanning/NodeStore.cs) keep integer node IDs stable as the collection grows. The node struct occupies 56 bytes on x64, down from 80, excluding name storage. Workers reuse repeated names with bounded caches.
3. [The tree](src/CoreSweep.Core/Scanning/ScannedVolumeTree.cs) rolls up totals by walking parent and sibling links. A 16-bit name filter rejects impossible character pairs before exact substring matching. A bounded heap keeps only the largest matches. Folder sorting caches one vector of IDs and formats just the requested rows.
4. [The storage profile](src/CoreSweep.Core/Scanning/SpaceProfile.cs) derives both charts and review leads in one pass. [Cleanup analysis](src/CoreSweep.Core/Analysis/IntelligentAnalyzer.cs) checks the same tree for relevant paths and project manifests.
5. The WPF host serves a bundled React interface through a local WebView2 mapping. It opens no HTTP listener.

</details>

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), [Node.js](https://nodejs.org/) with npm and WebView2. Node 22 was used for this build. Run from the repository root in PowerShell.

```powershell
# Build and launch the desktop app
.\scripts\build.ps1 -Run

# Build the portable app and standalone installer, then verify the payload
.\scripts\build.ps1 -Installer

# Also run the WebView2 interaction test and regenerate the screenshots
.\scripts\build.ps1 -Installer -Smoke

# Run unit tests and the reproducible benchmarks
dotnet test CoreSweep.slnx -c Release
dotnet run -c Release --project tests\CoreSweep.Bench
dotnet run -c Release --project tests\CoreSweep.Bench -- --profile "C:\Projects"
```

The installer build writes the portable ZIP, `release\CoreSweep-Setup.exe`, `release\SHA256SUMS.txt` and `publish\win-x64\CoreSweep.exe`. Before replacing the previous installer, the [package check](tests/CoreSweep.PackageCheck/Program.cs) applies the embedded payload over a simulated earlier installation and compares the extracted files with the portable build. It leaves Windows registration and shortcuts untouched. Generated binaries stay out of Git.

[Contributing](CONTRIBUTING.md) · [Report a safety issue](SECURITY.md) · [MIT license](LICENSE) · Shadow Studios
