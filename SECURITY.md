# CoreSweep safety policy

Starting with 3.0.2, the installed and portable CoreSweep.exe launchers request administrator privileges through the [Windows application manifest](https://learn.microsoft.com/en-us/windows/win32/sbscs/application-manifests#requestedexecutionlevel). Cancelling elevation prevents startup. This applies to the full application, including cleanup and the optional background monitor. Use only a trusted installation directory and keep the accompanying DLLs and interface files protected from modification. Entering another account’s administrator credentials switches the profile used for settings, app inventory and activity. Setup installs for all users.

## What to review before cleanup

- A scan creates a point-in-time index. Refresh it after moving files, changing a project or installing updates.
- Cache cleaner uses specific folder names under known application locations. It rechecks selected folders, user rules, browser protection and running apps before cleaning. A process can still start or change files during cleanup. Keep selected apps closed. App icons are loaded locally from desktop registrations.
- Suggested cache and build folders can contain local edits. A matching manifest indicates a possible rebuild path, without guaranteeing that everything in the directory can be restored.
- Name and size matches are leads for comparison. Even byte-identical files may both be required. Copy comparisons never add items to the cleanup plan.
- Recycle Bin requests for unsupported operations are blocked. Permanent deletion requires confirmation in the app. Back up important data first.

## Safeguards

The native host accepts messages from the bundled interface. Cleanup resolves selected IDs against the current report, checks permissions and exclusions, refreshes browser and reboot checks, and rejects protected paths. Ordinary folder cleanup inspects descendants for protected entries, links and exclusions. Certain Windows actions have separate restrictions and may be unavailable.

These checks cannot prevent every race with another program changing the filesystem. Avoid cleaning folders while another application is rewriting or synchronizing them. Some paths and file types are omitted from the scan when access is restricted.

Exclusions and up to 100 cleanup records are stored in the current user's roaming application data. Audit records can include file names. WebView2 stores its profile in local application data. Review screenshots, paths and logs before sharing them.

## Saved scans

The installed uninstaller keeps profile data by default. Selecting snapshots removes the local scan database and its sidecar files. Other switches cover preferences (including CoreSweep’s WebView2 profile), activity and history, and downloaded update files. Files in Recovery and portable UserData are preserved. Review which Windows account is shown before confirming.

Snapshot saving is opt-in. SQLite keeps paths, sizes, timestamps and aggregate counts for the current user under `%LOCALAPPDATA%\CoreSweep\Snapshots`. File names and paths can reveal sensitive information, especially after elevated scans. The database relies on Windows profile access controls and has no separate application-level encryption. Disable saving before indexing confidential locations. Clear snapshots to remove them from the active database. This does not erase independent backups.

Saved results never become a cleanup plan or a live tree. A full scan is available when recent filesystem changes, inaccessible items or hard links make comparisons uncertain.

## Updates

The native updater trusts the public ShadowStudios1/CoreSweep GitHub repository and GitHub’s HTTPS infrastructure. It accepts newer stable three-part version tags only. Setup must match the fixed repository asset URL, size, GitHub SHA-256 digest, expected product metadata and release version. Verification is repeated on cached files, and the file stays read-locked through launch. A digest from the release host cannot independently authenticate the publisher. Protect repository write access and release tags accordingly.

Update checks are enabled by default while the app is running. The switch in the sidebar is stored per user under HKCU\Software\Shadow Studios\CoreSweep. One completed installer is cached for retries under CoreSweep Updates in LocalAppData or, for elevated sessions, Program Files. The updater opens interactive Setup. It does not force-close CoreSweep or bypass Windows elevation.

## Reporting an issue

Use a private security advisory on the [CoreSweep repository](https://github.com/ShadowStudios1/CoreSweep/security) for safety bypasses or unintended deletion. Include the release version, Windows version, elevation state and a minimal reproduction using disposable files. Remove identifying paths and private content.
