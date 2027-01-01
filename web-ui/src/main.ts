import './shared/tokens.css';
import './shared/base.css';
import type { HostToWebMessage, SurfaceContext, SurfaceController, SurfaceId } from './shared/contract';
import { toast } from './shared/controls';
import { createHostBridge, type HostBridge } from './shared/ipc';
import { refreshAllSegs } from './shared/seg';
import { applyTheme, parseThemeParam, systemPrefersDark } from './shared/theme';
import { mountQuickTranslate } from './surfaces/quick';
import { mountResultCard } from './surfaces/result';
import { mountStudio } from './surfaces/studio/studio';

export const SURFACE_PARAM: Record<string, SurfaceId> = {
  result: 'result-card',
  'result-card': 'result-card',
  quick: 'quick-translate',
  'quick-translate': 'quick-translate',
  studio: 'studio',
};

export interface BootResult {
  bridge: HostBridge;
  controller: SurfaceController;
  surface: SurfaceId;
}

export function boot(win: Window = window, rootEl?: HTMLElement): BootResult {
  const params = new URLSearchParams(win.location.search);
  const surface = SURFACE_PARAM[params.get('surface') ?? 'result'] ?? 'result-card';
  const generation = Number.parseInt(params.get('generation') ?? '0', 10) || 0;
  const docEl = win.document.documentElement;

  applyTheme(parseThemeParam(params.get('theme')) ?? (systemPrefersDark() ? 'dark' : 'light'), docEl);
  if (params.get('glass') === '1') docEl.classList.add('glass');

  const bridge = createHostBridge(win);
  if (!bridge.hosted) docEl.classList.add('preview');

  const root = rootEl ?? win.document.getElementById('app') ?? win.document.body;
  const ctx: SurfaceContext = { send: bridge.send, surface, generation, hosted: bridge.hosted };
  const controller =
    surface === 'quick-translate'
      ? mountQuickTranslate(root, ctx)
      : surface === 'studio'
        ? mountStudio(root, ctx, params.get('panel'))
        : mountResultCard(root, ctx);

  bridge.listen((msg: HostToWebMessage) => {
    if (msg.type === 'themeChanged') {
      applyTheme(msg.dark ? 'dark' : 'light', docEl, { animate: true });
      requestAnimationFrame(refreshAllSegs);
    }
    try {
      controller.handle(msg);
    } catch (err) {
      console.error('[margin] failed to handle host message', msg.type, err);
      toast('error', '界面处理消息时出错');
    }
  });

  // Block WebView2 defaults that break the native feel.
  win.addEventListener('contextmenu', (e) => {
    const t = e.target as HTMLElement | null;
    if (!t?.closest('textarea, input, .md, .rc-src-text')) e.preventDefault();
  });
  win.addEventListener('dragover', (e) => e.preventDefault());
  win.addEventListener('drop', (e) => e.preventDefault());

  bridge.send({ type: 'uiReady', surface, generation });
  return { bridge, controller, surface };
}

const isTest = typeof import.meta !== 'undefined' && import.meta.env?.MODE === 'test';
if (!isTest && typeof window !== 'undefined') {
  const started = boot();
  if (!started.bridge.hosted) {
    // Standalone dev preview: a tiny simulated host, loaded as a separate chunk.
    void import('./preview/mock-host').then((m) => m.attachMockHost(started.bridge, started.surface));
  }
}
