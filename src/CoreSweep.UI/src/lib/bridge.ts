import type {
  AnalysisProgressEvent,
  AnalysisReport,
  AppInventory,
  AppReview,
  AppStatus,
  UpdateStatus,
  AuditLogEntry,
  CleanExecutionResult,
  CleanProgressEvent,
  DriveScanSummary,
  SavedIndex,
  SavedMatch,
  ExclusionConfig,
  ScanProgressEvent,
  SearchFilters,
  StorageNodeDto,
} from '../types/ipc';

interface WebViewHost {
  postMessage: (msg: unknown) => void;
  addEventListener: (type: 'message', listener: (ev: { data: unknown }) => void) => void;
}

declare global {
  interface Window {
    chrome?: {
      webview?: WebViewHost;
    };
  }
}

type PendingCall = {
  resolve: (data: unknown) => void;
  reject: (err: Error) => void;
};

class CoreSweepBridge {
  private pending = new Map<string, PendingCall>();
  private scanListeners = new Set<(ev: ScanProgressEvent) => void>();
  private analyzeListeners = new Set<(ev: AnalysisProgressEvent) => void>();
  private cleanListeners = new Set<(ev: CleanProgressEvent) => void>();
  private updateListeners = new Set<(state: UpdateStatus) => void>();
  private initialized = false;

  public get isHostConnected(): boolean {
    return Boolean(window.chrome?.webview);
  }

  private ensureInit(): void {
    if (this.initialized) return;
    this.initialized = true;

    window.chrome?.webview?.addEventListener('message', (ev) => {
      try {
        const msg = typeof ev.data === 'string' ? JSON.parse(ev.data) : ev.data;
        if (!msg || typeof msg !== 'object') return;

        if (msg.type === 'response' && msg.id) {
          const call = this.pending.get(msg.id);
          if (call) {
            this.pending.delete(msg.id);
            if (msg.ok) call.resolve(msg.data);
            else call.reject(new Error(msg.error || 'Unknown host error'));
          }
        } else if (msg.type === 'event') {
          if (msg.event === 'updateStatus') {
            this.updateListeners.forEach((fn) => fn(msg.data as UpdateStatus));
          } else if (msg.event === 'scanProgress') {
            this.scanListeners.forEach((fn) => fn(msg.data as ScanProgressEvent));
          } else if (msg.event === 'analyzeProgress') {
            this.analyzeListeners.forEach((fn) => fn(msg.data as AnalysisProgressEvent));
          } else if (msg.event === 'cleanProgress') {
            this.cleanListeners.forEach((fn) => fn(msg.data as CleanProgressEvent));
          }
        }
      } catch {
        // Ignore malformed host frames
      }
    });
  }

  getUpdateStatus() { return this.invoke<UpdateStatus>('getUpdateStatus'); }
  checkUpdates() { return this.invoke<UpdateStatus>('checkUpdates'); }
  setAutomaticUpdates(enabled: boolean) { return this.invoke<UpdateStatus>('setAutomaticUpdates', { enabled }); }
  onUpdateStatus(fn: (state: UpdateStatus) => void) {
    this.ensureInit();
    this.updateListeners.add(fn);
    return () => { this.updateListeners.delete(fn); };
  }

  getApps() { return this.invoke<AppInventory>('getApps'); }
  startUninstall(id: string) { return this.invoke<AppReview>('startUninstall', { id }); }
  scanLeftovers() { return this.invoke<AppInventory>('scanLeftovers'); }
  recycleLeftovers(ids: string[]) { return this.invoke<CleanExecutionResult>('recycleLeftovers', { ids }); }
  dismissReview() { return this.invoke<boolean>('dismissReview'); }

  tool<T>(method: string, payload?: unknown) { return this.invoke<T>(method, payload); }

  private invoke<T>(method: string, payload?: unknown): Promise<T> {
    this.ensureInit();
    if (!window.chrome?.webview) {
      return Promise.reject(new Error('CoreSweep native host not attached (running outside WebView2).'));
    }
    const id = Math.random().toString(36).slice(2, 10);
    return new Promise<T>((resolve, reject) => {
      this.pending.set(id, {
        resolve: (d) => resolve(d as T),
        reject,
      });
      window.chrome!.webview!.postMessage({ id, method, payload: payload ?? {} });
    });
  }

  public onScanProgress(cb: (ev: ScanProgressEvent) => void): () => void {
    this.ensureInit();
    this.scanListeners.add(cb);
    return () => this.scanListeners.delete(cb);
  }

  public onAnalyzeProgress(cb: (ev: AnalysisProgressEvent) => void): () => void {
    this.ensureInit();
    this.analyzeListeners.add(cb);
    return () => this.analyzeListeners.delete(cb);
  }

  public onCleanProgress(cb: (ev: CleanProgressEvent) => void): () => void {
    this.ensureInit();
    this.cleanListeners.add(cb);
    return () => this.cleanListeners.delete(cb);
  }

  public getStatus(): Promise<AppStatus> {
    return this.invoke<AppStatus>('getStatus');
  }

  public compareCopies(scanId: string, index: number): Promise<boolean> {
    return this.invoke('compareCopies', { scanId, index });
  }

  public cancelCompare(): Promise<boolean> {
    return this.invoke('cancelCompare');
  }

  public chooseFolder(): Promise<string> {
    return this.invoke('chooseFolder');
  }

  getSnapshots() { return this.invoke<SavedIndex>('getSnapshots'); }
  clearSnapshots() { return this.invoke<SavedIndex>('clearSnapshots'); }
  searchSnapshot(id: string, query: string) { return this.invoke<SavedMatch[]>('searchSnapshot', { id, query }); }

  public scanDrive(path: string, preferMft = true, refresh = false, save = false): Promise<DriveScanSummary> {
    return this.invoke<DriveScanSummary>('scanDrive', { path, preferMft, refresh, save });
  }

  public cancelScan(): Promise<{ cancelled: boolean }> {
    return this.invoke('cancelScan');
  }

  public getChildren(nodeId: number, sortBy = 'allocated', descending = true, offset = 0, limit = 250): Promise<StorageNodeDto[]> {
    return this.invoke<StorageNodeDto[]>('getChildren', { nodeId, sortBy, descending, offset, limit });
  }

  public getBreadcrumb(nodeId: number): Promise<StorageNodeDto[]> {
    return this.invoke<StorageNodeDto[]>('getBreadcrumb', { nodeId });
  }

  public getTopFiles(limit = 150, pathFilter?: string, extensionFilter?: string): Promise<StorageNodeDto[]> {
    return this.invoke<StorageNodeDto[]>('getTopFiles', { limit, pathFilter, extensionFilter });
  }

  public getTopFolders(
    limit = 150,
    mode: 'subtree' | 'direct' = 'subtree',
    pathFilter?: string,
    minDepth?: number
  ): Promise<StorageNodeDto[]> {
    return this.invoke<StorageNodeDto[]>('getTopFolders', { limit, mode, pathFilter, minDepth });
  }

  public searchTree(query: string, limit = 120, filters: SearchFilters = {}): Promise<StorageNodeDto[]> {
    return this.invoke<StorageNodeDto[]>('searchTree', { query, limit, ...filters });
  }

  public analyze(systemAudit = false): Promise<AnalysisReport> {
    return this.invoke<AnalysisReport>('analyze', { systemAudit });
  }

  public getExclusions(): Promise<ExclusionConfig> {
    return this.invoke<ExclusionConfig>('getExclusions');
  }

  public addExclusion(pattern: string, matchType: 'ExactPath' | 'PathPrefix' | 'Glob', note?: string): Promise<ExclusionConfig> {
    return this.invoke<ExclusionConfig>('addExclusion', { pattern, matchType, note });
  }

  public removeExclusion(id: string): Promise<ExclusionConfig> {
    return this.invoke<ExclusionConfig>('removeExclusion', { id });
  }

  public updateShields(config: Omit<ExclusionConfig, 'rules'>): Promise<ExclusionConfig> {
    return this.invoke<ExclusionConfig>('updateShields', config);
  }

  public executeClean(candidateIds: string[], permanentDelete: boolean): Promise<CleanExecutionResult> {
    return this.invoke<CleanExecutionResult>('executeClean', { candidateIds, permanentDelete });
  }

  public deleteCustomPath(path: string, permanentDelete: boolean): Promise<CleanExecutionResult> {
    return this.invoke<CleanExecutionResult>('deleteCustomPath', { path, permanentDelete });
  }

  public executeRemediation(actionKind: string, target: string): Promise<{ ok: boolean; message: string }> {
    return this.invoke('executeRemediation', { actionKind, target });
  }

  public getAuditLog(): Promise<AuditLogEntry[]> {
    return this.invoke<AuditLogEntry[]>('getAuditLog');
  }
}

export const bridge = new CoreSweepBridge();
