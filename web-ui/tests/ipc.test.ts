import { describe, expect, it, vi } from 'vitest';
import { createHostBridge, decodeHostMessage } from '../src/shared/ipc';
import { boot } from '../src/main';

describe('host bridge', () => {
  it('posts camelCase JSON strings through window.ipc', () => {
    const postMessage = vi.fn();
    const win = { ipc: { postMessage } } as unknown as Window;
    const bridge = createHostBridge(win);
    expect(bridge.hosted).toBe(true);
    bridge.send({ type: 'togglePin', surface: 'result-card', pinned: true });
    expect(postMessage).toHaveBeenCalledWith('{"type":"togglePin","surface":"result-card","pinned":true}');
  });

  it('works without window.ipc (preview) and never throws', () => {
    const win = {} as Window;
    const bridge = createHostBridge(win);
    expect(bridge.hosted).toBe(false);
    const seen: string[] = [];
    bridge.onOutgoing((m) => seen.push(m.type));
    expect(() => bridge.send({ type: 'clearCache' })).not.toThrow();
    expect(seen).toEqual(['clearCache']);
  });

  it('buffers host pushes that arrive before the surface listens', () => {
    const win = {} as Window;
    const bridge = createHostBridge(win);
    win.__marginReceive!({ type: 'toast', level: 'ok', message: 'a' });
    win.__marginReceive!('{"type":"toast","level":"info","message":"b"}');
    const got: string[] = [];
    bridge.listen((m) => got.push(m.type === 'toast' ? m.message : m.type));
    expect(got).toEqual(['a', 'b']);
  });

  it('rejects junk and unknown message types', () => {
    expect(decodeHostMessage('not json')).toBeNull();
    expect(decodeHostMessage({ type: 'evalScript', code: 'x' })).toBeNull();
    expect(decodeHostMessage(42)).toBeNull();
    expect(decodeHostMessage({ type: 'themeChanged', dark: true, mode: 'night' })?.type).toBe('themeChanged');
  });
});

describe('boot', () => {
  it.each(['quick', 'result'])('boots %s without importing Studio', async (surface) => {
    vi.resetModules();
    const loadStudio = vi.fn(() => ({}));
    vi.doMock('../src/surfaces/studio/studio', loadStudio);
    try {
      window.history.replaceState({}, '', '/?surface=' + surface);
      const { boot: coldBoot } = await import('../src/main');
      const res = await coldBoot(window, document.createElement('div'));
      res.controller.destroy();
      expect(loadStudio).not.toHaveBeenCalled();
    } finally {
      vi.doUnmock('../src/surfaces/studio/studio');
    }
  });

  it('sends uiReady with the mapped surface id and generation', async () => {
    window.history.replaceState({}, '', '/?surface=quick&theme=light&generation=7');
    const postMessage = vi.fn();
    (window as Window).ipc = { postMessage };
    const root = document.createElement('div');
    document.body.appendChild(root);
    const pending = boot(window, root);
    expect(root.childElementCount).toBe(0);
    expect(postMessage).not.toHaveBeenCalled();
    // Host pushes during the lazy import must survive and replay before uiReady.
    window.__marginReceive!({ type: 'quickInitSnapshot', text: 'early text', targetLang: 'en', canVision: false, autoTrigger: false, imageToken: null, imageDataUrl: null, imageWidth: null, imageHeight: null, ocrBadge: null });
    const res = await pending;
    expect(root.querySelector<HTMLTextAreaElement>('.qt-input')?.value).toBe('early text');
    expect(res.surface).toBe('quick-translate');
    expect(document.documentElement.dataset.theme).toBe('light');
    const msgs = postMessage.mock.calls.map((c) => JSON.parse(c[0] as string));
    expect(msgs).toContainEqual({ type: 'uiReady', surface: 'quick-translate', generation: 7 });
    res.controller.destroy();
    delete (window as Window).ipc;
  });

  it('applies themeChanged pushes from the host', async () => {
    window.history.replaceState({}, '', '/?surface=result&theme=dark');
    (window as Window).ipc = { postMessage: vi.fn() };
    const root = document.createElement('div');
    document.body.appendChild(root);
    const res = await boot(window, root);
    expect(root.querySelector('.surface-result')).not.toBeNull();
    window.__marginReceive!({ type: 'themeChanged', dark: false, mode: 'paper' });
    expect(document.documentElement.dataset.theme).toBe('light');
    res.controller.destroy();
    delete (window as Window).ipc;
  });

  it('marks standalone preview when no native host exists', async () => {
    window.history.replaceState({}, '', '/?surface=studio');
    const root = document.createElement('div');
    document.body.appendChild(root);
    const res = await boot(window, root);
    expect(root.querySelector('.surface-studio')).not.toBeNull();
    expect(res.bridge.hosted).toBe(false);
    expect(document.documentElement.classList.contains('preview')).toBe(true);
    res.controller.destroy();
  });
});
