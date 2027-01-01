import type { HostToWebMessage, SendFn, StudioSnapshotMsg, SyncPreviewDiff } from '../../shared/contract';

export type PanelId = 'home' | 'route' | 'keys' | 'terms' | 'sync';

export const PANELS: ReadonlyArray<{ id: PanelId; label: string; icon: 'grid' | 'activity' | 'keyboard' | 'book' | 'sync' }> = [
  { id: 'home', label: '总览', icon: 'grid' },
  { id: 'route', label: '通道与熔断', icon: 'activity' },
  { id: 'keys', label: '快捷键与边界', icon: 'keyboard' },
  { id: 'terms', label: '术语库', icon: 'book' },
  { id: 'sync', label: '浏览器同步', icon: 'sync' },
];

const ALIASES: Record<string, PanelId> = {
  home: 'home',
  overview: 'home',
  route: 'route',
  routes: 'route',
  routing: 'route',
  channels: 'route',
  providers: 'route',
  keys: 'keys',
  hotkeys: 'keys',
  shortcuts: 'keys',
  boundaries: 'keys',
  prefs: 'keys',
  terms: 'terms',
  glossary: 'terms',
  sync: 'sync',
  import: 'sync',
  browser: 'sync',
};

export function normalizePanel(id: string | null | undefined): PanelId | null {
  if (!id) return null;
  return ALIASES[id.toLowerCase()] ?? null;
}

/** Shared mutable studio state across panels. */
export interface StudioStore {
  snapshot: StudioSnapshotMsg | null;
  /** When the snapshot arrived (ms), used to age `remainingSecs` if no epoch. */
  snapshotAt: number;
  pendingPreview: { diff: SyncPreviewDiff; rawJson: string } | null;
}

export interface StudioEnv {
  send: SendFn;
  store: StudioStore;
  goto(panel: PanelId, opts?: { focus?: string }): void;
  /** Ask other panels to repaint (e.g. home sync card after a preview arrives). */
  repaint(): void;
}

export interface Panel {
  readonly el: HTMLElement;
  update(s: StudioSnapshotMsg): void;
  handle?(msg: HostToWebMessage): void;
  tick?(now: number): void;
  onShow?(opts?: { focus?: string }): void;
  repaint?(): void;
}

export function remainingCooldown(
  circuit: { state: string; untilEpochMs?: number; remainingSecs?: number },
  snapshotAt: number,
  now: number,
): number {
  if (circuit.state !== 'cooling') return 0;
  if (typeof circuit.untilEpochMs === 'number' && circuit.untilEpochMs > 0) {
    return Math.max(0, Math.ceil((circuit.untilEpochMs - now) / 1000));
  }
  const base = circuit.remainingSecs ?? 0;
  return Math.max(0, base - Math.floor((now - snapshotAt) / 1000));
}
