# CoreSweep roadmap

## 2.2.0 · Indexing and storage history

- Keep one searchable local index and up to 90 scan summaries in an opt-in SQLite database. Memory-mapped reads, compact pages and shared parent paths keep saved searches independent of the live tree.
- Track an open folder scan with Windows change notifications. Refresh changed directories, reuse clean listings and fall back to full enumeration when tracking is unreliable. Direct MFT scans continue to read the volume.
- Adapt folder concurrency to memory pressure and queue integer IDs instead of full paths.
- Compare two scans with a size chart, net change and the largest increases and decreases by top-level entry and file type. Keep saved results read-only.
- Cover scan correctness, persistence, recovery and desktop interactions in automated tests.

## Shipped together in 3.0.0

The planned 2.3.0 and 3.0.0 milestones share one installer and tag. The [release notes](docs/releases/v3.0.0.md) describe available features. The following list distinguishes delivered work from ongoing research.

| Area | Included | Remaining |
| --- | --- | --- |
| Monitoring | Optional independent process, foreground sampling, idle folder refresh, journal checkpoint and repeated growth | Replay individual journal records across restarts, app-level growth alerts and system notifications |
| Apps | Installation change history, size estimates, dependencies and missing paths, queue, Windows Settings handoff | Native Store inventory, game library relocation and deeper checks of services, tasks and registrations |
| Cleanup | Built-in cache inspection, restricted folder name rules, impact preview, recovery for verified copies | Workload-specific profiles, expanded recovery and verified third-party rule distribution |
| Comparison | SHA-256 verification with hard-link checks, related filenames, image previews and visual comparison | Perceptual audio and video comparison |
| Interface | Zoomable maps, command palette, accents, compact sidebar, Hindi navigation and reduced motion | Full interface translations, broader list virtualization and native rendering benchmarks |
| Distribution | Portable profile, local interactive WinGet manifest, transaction rollback and GitHub provenance | Published WinGet catalog entry, reproducible binaries, Authenticode, independent signing and user-selected rollback |
| Measurements | Scan, refresh, search and managed memory measurements | Repeatable launch, idle and frame-time benchmarks |

## Original 2.3.0 scope · Background monitoring, apps and cleanup

- Add a lightweight, optional background process independent of WebView2. Use the NTFS change journal where available for catch-up after restarts, bounded work queues, idle scheduling, incremental hashing and change notifications. Highlight repeated growth and unusual increases by folder and application.
- Track app launches, frequency and active duration locally with permission. Measure installed files, settings and cache footprints. Review broken registrations and dependencies, queue interactive removals, support eligible Store apps and help relocate supported applications and game libraries.
- Add opt-in installation snapshots and evidence-based checks for abandoned data, registry entries, shortcuts, scheduled tasks, services and startup entries.
- Introduce declarative cache rules for browsers, developer tools, containers, games, creative tools, messaging apps, local AI caches and supported Windows servicing tools. Protect user data, active work and shared dependencies.
- Find exact duplicates with staged content checks, hard-link awareness, side-by-side file previews and suggestions for which copy to retain.

## Original 3.0.0 scope · Personalization, recovery and interface

- Use opt-in local activity patterns to adapt recommendations to creative work, development, gaming and everyday use. Add cleanup simulation with impact, rebuild costs and before-and-after views. Provide quarantine, undo and retention controls for eligible files.
- Compare similar images, videos, music, document versions and archives, with previews and explicit review.
- Redesign the dashboard with interactive sunburst and zoomable treemap views, history and category charts, animation, themes, accents, compact layouts, keyboard navigation, a command palette, localization and reduced motion. Virtualize large result lists and evaluate native UI options against measured WebView2 overhead.
- Add community rule editing and restricted extensions, portable settings isolation, WinGet packaging, reproducible builds, independent release signatures and rollback.
- Publish benchmark methodology and regression results covering launch time, memory, idle activity, search latency, refresh time and UI smoothness.

Future milestones are plans. Performance targets will be evaluated with repeatable workloads and published separately from measured results.
