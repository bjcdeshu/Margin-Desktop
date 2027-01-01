import type { HostToWebMessage, SendFn, WebToHostMessage } from './contract';

declare global {
  interface Window {
    ipc?: { postMessage(message: string): void };
    __marginReceive?: (msg: HostToWebMessage | string) => void;
  }
}

export type Receiver = (msg: HostToWebMessage) => void;

const KNOWN_TYPES = new Set<HostToWebMessage['type']>([
  'themeChanged',
  'resultRunStarted',
  'resultRunDelta',
  'resultRunCompleted',
  'resultRunFailed',
  'quickInitSnapshot',
  'studioSnapshot',
  'importPreviewReady',
  'importApplied',
  'providerTestResult',
  'toast',
]);

/** Parse + validate the discriminant of a host push. Returns null for junk. */
export function decodeHostMessage(raw: unknown): HostToWebMessage | null {
  let value = raw;
  if (typeof value === 'string') {
    try {
      value = JSON.parse(value);
    } catch {
      return null;
    }
  }
  if (!value || typeof value !== 'object') return null;
  const type = (value as { type?: unknown }).type;
  if (typeof type !== 'string' || !KNOWN_TYPES.has(type as HostToWebMessage['type'])) return null;
  return value as HostToWebMessage;
}

export interface HostBridge {
  readonly hosted: boolean;
  send: SendFn;
  /** Attach the live receiver; any messages that arrived earlier are flushed in order. */
  listen(receiver: Receiver): void;
  /** Dev-preview hook: observe outgoing messages when no native host exists. */
  onOutgoing(fn: (msg: WebToHostMessage) => void): void;
  /** Inject a host message (used by the preview host and tests). */
  receive(raw: unknown): void;
}

export function createHostBridge(win: Window = window): HostBridge {
  const hosted = typeof win.ipc?.postMessage === 'function';
  const backlog: HostToWebMessage[] = [];
  const outgoing: Array<(msg: WebToHostMessage) => void> = [];
  let receiver: Receiver | null = null;

  const receive = (raw: unknown): void => {
    const msg = decodeHostMessage(raw);
    if (!msg) return;
    if (receiver) receiver(msg);
    else backlog.push(msg);
  };

  win.__marginReceive = receive;

  return {
    hosted,
    send(msg) {
      if (hosted) {
        win.ipc!.postMessage(JSON.stringify(msg));
      }
      for (const fn of outgoing) fn(msg);
    },
    listen(fn) {
      receiver = fn;
      while (backlog.length) fn(backlog.shift()!);
    },
    onOutgoing(fn) {
      outgoing.push(fn);
    },
    receive,
  };
}

let runSeq = 0;
export function newRunId(): string {
  runSeq += 1;
  return `w${Date.now().toString(36)}-${runSeq}`;
}
