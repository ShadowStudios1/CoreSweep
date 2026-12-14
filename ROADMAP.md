# CoreSweep roadmap

## 2.2.0 · Indexing and storage history

- Keep one searchable local index and up to 90 scan summaries in an opt-in SQLite database. Memory-mapped reads, compact pages and shared parent paths keep saved searches independent of the live tree.
- Track an open folder scan with Windows change notifications. Refresh changed directories, reuse clean listings and fall back to full enumeration when tracking is unreliable. Direct MFT scans continue to read the volume.
- Adapt folder concurrency to memory pressure and queue integer IDs instead of full paths.
- Compare two scans with a size chart, net change and the largest increases and decreases by top-level entry and file type. Keep saved results read-only.
- Cover scan correctness, persistence, recovery and desktop interactions in automated tests.

## 2.3.0 · Background monitoring, apps and cleanup

- Add a lightweight, optional background process independent of WebView2. Use the NTFS change journal where available for catch-up after restarts, bounded work queues, idle scheduling, incremental hashing and change notifications. Highlight repeated growth and unusual increases by folder and application.
- Track app launches, frequency and active duration locally with permission. Measure installed files, settings and cache footprints. Review broken registrations and dependencies, queue interactive removals, support eligible Store apps and help relocate supported applications and game libraries.
- Add opt-in installation snapshots and evidence-based checks for abandoned data, registry entries, shortcuts, scheduled tasks, services and startup entries.
- Introduce declarative cache rules for browsers, developer tools, containers, games, creative tools, messaging apps, local AI caches and supported Windows servicing tools. Protect user data, active work and shared dependencies.
- Find exact duplicates with staged content checks, hard-link awareness, side-by-side file previews and suggestions for which copy to retain.

## 3.0.0 · Personalization, recovery and interface

- Use opt-in local activity patterns to adapt recommendations to creative work, development, gaming and everyday use. Add cleanup simulation with impact, rebuild costs and before-and-after views. Provide quarantine, undo and retention controls for eligible files.
- Compare similar images, videos, music, document versions and archives, with previews and explicit review.
- Redesign the dashboard with interactive sunburst and zoomable treemap views, history and category charts, animation, themes, accents, compact layouts, keyboard navigation, a command palette, localization and reduced motion. Virtualize large result lists and evaluate native UI options against measured WebView2 overhead.
- Add community rule editing and restricted extensions, portable settings isolation, WinGet packaging, reproducible builds, independent release signatures and rollback.
- Publish benchmark methodology and regression results covering launch time, memory, idle activity, search latency, refresh time and UI smoothness.

Future milestones are plans. Performance targets will be evaluated with repeatable workloads and published separately from measured results.
