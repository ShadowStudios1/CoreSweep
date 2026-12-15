export interface DriveSummary {
  letter: string;
  rootPath: string;
  label: string;
  fileSystem: string;
  driveType: string;
  totalBytes: number;
  freeBytes: number;
  usedBytes: number;
  usedPercent: number;
  supportsNtfsMft: boolean;
  isSystemDrive: boolean;
}

export interface ScanProgressEvent {
  scanId: string;
  driveRoot: string;
  engine: string;
  phase: string;
  recordsProcessed: number;
  totalEstimatedRecords: number;
  bytesDiscovered: number;
  elapsedMs: number;
  recordsPerSecond: number;
  percentComplete: number;
  isComplete: boolean;
  errorMessage?: string;
}

export interface StorageNodeDto {
  nodeId: number;
  parentId: number;
  name: string;
  fullPath: string;
  isDirectory: boolean;
  isReparsePoint: boolean;
  isProtected: boolean;
  protectionReason?: string;
  logicalBytes: number;
  allocatedBytes: number;
  fileCount: number;
  folderCount: number;
  percentOfParent: number;
  percentOfVolume: number;
  lastModifiedUnixMs: number;
  extension: string;
  hasChildren: boolean;
}

export interface ScanPoint {
  id: string;
  root: string;
  engine: string;
  at: number;
  bytes: number;
  files: number;
  directories: number;
  denied: number;
  completeBreakdown: boolean;
  types: SpaceBucket[];
  children: SpaceBucket[];
}
export interface SavedIndex { points: ScanPoint[]; indexed: number; diskBytes: number }
export interface SavedMatch { path: string; bytes: number; directory: boolean }

export interface DriveScanSummary {
  refreshMode: string;
  foldersRead: number;
  foldersReused: number;
  tracking: boolean;
  saved: boolean;
  saveMs: number;
  storageWarning: string | null;
  scanId: string;
  rootPath: string;
  engineUsed: string;
  isElevated: boolean;
  totalAllocatedBytes: number;
  totalLogicalBytes: number;
  totalFiles: number;
  totalDirectories: number;
  skippedReparsePoints: number;
  accessDeniedCount: number;
  elapsedMs: number;
  rootNodeId: number;
  topChildren: StorageNodeDto[];
  largestFiles: StorageNodeDto[];
  fileTypes: SpaceBucket[];
  ageBands: SpaceBucket[];
  insights: { title: string; detail: string; bytes: number; items: StorageNodeDto[]; canCompare: boolean }[];
}

export interface SpaceBucket { label: string; bytes: number; files: number }

export interface SearchFilters {
  minBytes?: number;
  olderDays?: number;
  kind?: 'files' | 'folders' | 'all';
  fileType?: string;
}

export interface RemediationAction {
  label: string;
  actionKind: 'OpenUri' | 'LaunchTool' | 'OpenFolder' | 'CopyCommand';
  target: string;
  arguments?: string;
}

export interface RemediationGuide {
  id: string;
  title: string;
  whyManual: string;
  targetPath: string;
  estimatedBytes: number;
  steps: string[];
  actions: RemediationAction[];
}

export interface CleanupCandidate {
  id: string;
  title: string;
  path: string;
  category: string;
  tier: 'SafeRecommended' | 'RegenerableDevAndCache' | 'ReviewOptional' | 'ManualGuidedOnly';
  bytes: number;
  fileCount: number;
  lastModifiedUnixMs: number;
  isDirectory: boolean;
  defaultSelected: boolean;
  requiresAdmin: boolean;
  canDeleteDirectly: boolean;
  canRecycle: boolean;
  isExcluded: boolean;
  isProtected: boolean;
  protectionReason?: string;
  detectionReason: string;
  evidenceTags: string[];
  cleanActionType?: string;
  remediation?: RemediationGuide;
}

export interface SystemHealthSnapshot {
  installedAppCount: number;
  activeStoreAppCount: number;
  activeBrowsersDetected: string[];
  rebootPending: boolean;
  winSxSReclaimableBytes: number;
  vssUsedBytes: number;
  vssMaxBytes: number;
  restorePointCount: number;
  hibernationBytes: number;
}

export interface AnalysisStageStatus {
  id: string;
  label: string;
  status: 'pending' | 'running' | 'done';
  detail: string;
  elapsedMs: number;
}

export interface AnalysisProgressEvent {
  analysisId: string;
  phase: string;
  activeDetail: string;
  completedStages: number;
  totalStages: number;
  percentComplete: number;
  candidatesFound: number;
  reclaimableBytesSoFar: number;
  elapsedMs: number;
  dismPending: boolean;
  isComplete: boolean;
  stages: AnalysisStageStatus[];
}

export interface AnalysisReport {
  rootPath: string;
  isElevated: boolean;
  windowsUpdateRebootPending: boolean;
  dismAnalysisPending?: boolean;
  elapsedMs: number;
  totalReclaimableBytes: number;
  safeRecommendedBytes: number;
  regenerableBytes: number;
  reviewOptionalBytes: number;
  candidates: CleanupCandidate[];
  manualGuides: RemediationGuide[];
  systemSnapshot: SystemHealthSnapshot;
}

export interface ExclusionRule {
  id: string;
  pattern: string;
  matchType: 'ExactPath' | 'PathPrefix' | 'Glob';
  note?: string;
  createdUnixMs: number;
}

export interface ExclusionConfig {
  protectActiveBrowsers: boolean;
  protectPersonalLibraries: boolean;
  protectGameSaves: boolean;
  protectHibernation: boolean;
  rules: ExclusionRule[];
}

export interface CleanProgressEvent {
  completedItems: number;
  totalItems: number;
  currentTarget: string;
  bytesReclaimedSoFar: number;
  filesRemovedSoFar: number;
}

export interface CleanItemOutcome {
  candidateId: string;
  title: string;
  path: string;
  status: string;
  bytesFreed: number;
  filesDeleted: number;
  message?: string;
}

export interface CleanExecutionResult {
  permanentDelete: boolean;
  driveFreeBeforeBytes: number;
  driveFreeAfterBytes: number;
  netDriveReclaimedBytes: number;
  reportedDeletedBytes: number;
  deletedFileCount: number;
  succeededItemCount: number;
  blockedBySafetyCount: number;
  failedOrLockedCount: number;
  elapsedMs: number;
  outcomes: CleanItemOutcome[];
  followUpGuides: RemediationGuide[];
}

export interface AuditLogEntry {
  id: string;
  timestampUnixMs: number;
  driveRoot: string;
  permanentDelete: boolean;
  netReclaimedBytes: number;
  deletedFiles: number;
  succeededItems: number;
  blockedItems: number;
  lockedOrFailedItems: number;
  deletedTitles: string[];
}

export interface AppStatus {
  canUninstall: boolean;
  isElevated: boolean;
  appVersion: string;
  drives: DriveSummary[];
  exclusions: ExclusionConfig;
  osVersion: string;
}

export type AppView = 'drives' | 'explorer' | 'cleaner' | 'apps' | 'exclusions' | 'remediation' | 'audit' | 'snapshots' | 'copies' | 'recovery' | 'monitor' | 'cache' | 'settings';

export interface InstalledApp {
  id: string;
  name: string;
  publisher: string;
  version: string;
  bytes: number;
  scope: string;
  shared: boolean;
  uninstaller: string | null;
  lastLaunch: number | null;
  running: boolean;
}

export interface AppFolder {
  id: string;
  path: string;
  bytes: number;
  files: number;
  source: string;
}

export type AppReview = { app: InstalledApp; folders: AppFolder[] | null };
export type AppInventory = { apps: InstalledApp[]; review: AppReview | null };

export interface UpdateStatus {
  phase: 'idle' | 'checking' | 'downloading' | 'waiting' | 'ready' | 'verifying' | 'opening' | 'opened' | 'current' | 'available' | 'error';
  enabled: boolean;
  checkedAt: number | null;
  version: string | null;
  percent: number;
  message: string | null;
}
