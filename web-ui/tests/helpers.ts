import { vi } from 'vitest';
import type { HostToWebMessage, SurfaceContext, SurfaceId, WebToHostMessage } from '../src/shared/contract';

export interface Harness {
  ctx: SurfaceContext;
  sent: WebToHostMessage[];
  root: HTMLElement;
  last<T extends WebToHostMessage['type']>(type: T): Extract<WebToHostMessage, { type: T }> | undefined;
  all<T extends WebToHostMessage['type']>(type: T): Array<Extract<WebToHostMessage, { type: T }>>;
}

export function harness(surface: SurfaceId): Harness {
  const sent: WebToHostMessage[] = [];
  const root = document.createElement('div');
  document.body.appendChild(root);
  const ctx: SurfaceContext = { send: vi.fn((m: WebToHostMessage) => void sent.push(m)), surface, generation: 1, hosted: true };
  return {
    ctx,
    sent,
    root,
    last: (type) => [...sent].reverse().find((m) => m.type === type) as never,
    all: (type) => sent.filter((m) => m.type === type) as never,
  };
}

export function key(keyName: string, init: KeyboardEventInit = {}, target: EventTarget = document.body): KeyboardEvent {
  const ev = new KeyboardEvent('keydown', { key: keyName, bubbles: true, cancelable: true, ...init });
  target.dispatchEvent(ev);
  return ev;
}

export function click(el: Element | null | undefined): void {
  if (!el) throw new Error('click target missing');
  (el as HTMLElement).click();
}

export function byText<T extends HTMLElement = HTMLElement>(root: ParentNode, selector: string, text: string): T | undefined {
  return Array.from(root.querySelectorAll<T>(selector)).find((e) => (e.textContent ?? '').includes(text));
}

export const started = (over: Partial<Extract<HostToWebMessage, { type: 'resultRunStarted' }>> = {}): Extract<HostToWebMessage, { type: 'resultRunStarted' }> => ({
  type: 'resultRunStarted',
  runId: 'r1',
  scene: 'region-ocr',
  action: 'translate',
  sourceText: 'KV Cache quantization reduces memory bandwidth pressure.',
  targetLang: 'zh-CN',
  ocrBadge: 'PP-OCRv6 · 24ms',
  imageToken: 'img-1',
  imageDataUrl: null,
  imageWidth: 612,
  imageHeight: 64,
  canVision: true,
  ...over,
});

export const flush = (): Promise<void> => new Promise((r) => setTimeout(r, 0));
