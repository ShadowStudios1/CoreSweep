# Security & Safety Policy

CoreSweep operates with elevated Administrator privileges on Windows and performs permanent file operations. Safety is treated as a primary security boundary.

## Multi-Layer Protection Model

1. **Path Canonicalization & Junction Safety:** Every deletion target is normalized and checked for reparse points (`FILE_ATTRIBUTE_REPARSE_POINT`) so NTFS junctions/symlinks (e.g. `Documents and Settings`) are never traversed.
2. **Immutable System Denylist:** Core Windows directories (`System32`, `SysWOW64`, `WinSxS` direct file access, `Boot`, `Recovery`, `servicing`, `WindowsApps`, `System Volume Information`), kernel files (`hiberfil.sys`, `pagefile.sys`, `swapfile.sys`, `$MFT`), and user profile roots are rejected at the engine level regardless of UI state.
3. **Live Context Guards:** Active browser profiles (Opera, Chrome, Edge, Brave, Firefox when enabled), pending Windows Update caches when `RebootPending` is true, and persistent user exclusions are validated immediately before any delete call.
4. **Guided Remediation Fallback:** Locked or high-risk OS surfaces (e.g., active browser site IndexedDB, TrustedInstaller-locked files, system restore limits) are surfaced as step-by-step guided actions instead of forced overrides.

## Reporting a Vulnerability

If you discover a safety bypass, path traversal issue, or unintended deletion rule, please open a private security advisory or report details with reproduction steps before disclosing publicly.
