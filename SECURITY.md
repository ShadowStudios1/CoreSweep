# CoreSweep safety policy

CoreSweep runs with the caller's permissions. Direct volume reads and some optional Windows checks require administrator access. Setup installs for all users.

## What to review before cleanup

- A scan creates a point-in-time index. Refresh it after moving files, changing a project or installing updates.
- Suggested cache and build folders can contain local edits. A matching manifest indicates a possible rebuild path, without guaranteeing that everything in the directory can be restored.
- Name and size matches are leads for comparison. Even byte-identical files may both be required. Copy comparisons never add items to the cleanup plan.
- Recycle Bin requests for unsupported operations are blocked. Permanent deletion requires confirmation in the app. Back up important data first.

## Safeguards

The native host accepts messages from the bundled interface. Cleanup resolves selected IDs against the current report, checks permissions and exclusions, refreshes browser and reboot checks, and rejects protected paths. Ordinary folder cleanup inspects descendants for protected entries, links and exclusions. Certain Windows actions have separate restrictions and may be unavailable.

These checks cannot prevent every race with another program changing the filesystem. Avoid cleaning folders while another application is rewriting or synchronizing them. Some paths and file types are omitted from the scan when access is restricted.

Exclusions and up to 100 cleanup records are stored in the current user's roaming application data. Audit records can include file names. WebView2 stores its profile in local application data. Review screenshots, paths and logs before sharing them.

## Reporting an issue

Use a private security advisory on the [CoreSweep repository](https://github.com/ShadowStudios1/CoreSweep/security) for safety bypasses or unintended deletion. Include the release version, Windows version, elevation state and a minimal reproduction using disposable files. Remove identifying paths and private content.
