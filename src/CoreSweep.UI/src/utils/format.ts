export function formatBytes(bytes: number, decimals = 2): string {
  if (!Number.isFinite(bytes) || bytes <= 0) return '0 B';
  const k = 1024;
  const sizes = ['B', 'KB', 'MB', 'GB', 'TB'];
  const i = Math.min(sizes.length - 1, Math.floor(Math.log(bytes) / Math.log(k)));
  const val = bytes / Math.pow(k, i);
  return `${val.toFixed(i === 0 ? 0 : decimals)} ${sizes[i]}`;
}

export function formatNumber(n: number): string {
  return new Intl.NumberFormat('en-US').format(Math.round(n));
}

export function formatDuration(ms: number): string {
  if (ms < 1000) return `${ms} ms`;
  return `${(ms / 1000).toFixed(2)} s`;
}

export function formatDate(unixMs: number): string {
  if (!unixMs || unixMs <= 0) return '—';
  const d = new Date(unixMs);
  return d.toLocaleDateString('en-CA'); // YYYY-MM-DD
}

export function formatCategoryLabel(cat: string): string {
  const map: Record<string, string> = {
    WindowsInstallerOrphans: 'Installer Orphans',
    WindowsUpdateAndLogs: 'Windows & Updates',
    DriverAndGpuCaches: 'GPU & Drivers',
    UninstalledAppLeftovers: 'Uninstalled Apps',
    UnusedBrowsers: 'Unused Browsers',
    InstallersAndArchives: 'Setup Files',
    DevBuildArtifacts: 'Dev Build Outputs',
    PackageAndIdeCaches: 'Package & IDE Caches',
    TempAndCrashDumps: 'Temp & Logs',
    BrowserSiteBloatAdvisory: 'Browser Site Data',
    SystemRestoreAndHibernation: 'System Storage',
  };
  return map[cat] ?? cat;
}

export function scanLabel(path: string): string {
  return path.split('\\').at(-1) || path;
}

export function relativePath(root: string, path: string): string {
  return path.startsWith(root) ? scanLabel(root) + path.slice(root.length) : path;
}
