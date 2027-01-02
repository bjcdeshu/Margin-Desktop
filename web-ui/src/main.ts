import './shared/tokens.css';
import './shared/base.css';
import type { HostToWebMessage, SurfaceContext, SurfaceController, SurfaceId } from './shared/contract';
import { toast } from './shared/controls';
import { createHostBridge, type HostBridge } from './shared/ipc';
import { refreshAllSegs } from './shared/seg';
import { applyTheme, parseThemeParam, systemPrefersDark } from './shared/theme';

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

export async function boot(win: Window = window, rootEl?: HTMLElement): Promise<BootResult> {
  const params = new URLSearchParams(win.location.search);
  const surface = SURFACE_PARAM[params.get('surface') ?? 'result'] ?? 'result-card';
  const generation = Number.parseInt(params.get('generation') ?? '0', 10) || 0;
  const docEl = win.document.documentElement;

  applyTheme(parseThemeParam(params.get('theme')) ?? (systemPrefersDark() ? 'dark' : 'light'), docEl);
  const bridge = createHostBridge(win);
  if (!bridge.hosted) docEl.classList.add('preview');

  const root = rootEl ?? win.document.getElementById('app') ?? win.document.body;
  const ctx: SurfaceContext = { send: bridge.send, surface, generation, hosted: bridge.hosted };
  // The bridge buffers early pushes while Vite loads this surface and its CSS.
  let controller: SurfaceController;
  if (surface === 'quick-translate') {
    const { mountQuickTranslate } = await import('./surfaces/quick');
    controller = mountQuickTranslate(root, ctx);
  } else if (surface === 'studio') {
    const { mountStudio } = await import('./surfaces/studio/studio');
    controller = mountStudio(root, ctx, params.get('panel'));
  } else {
    const { mountResultCard } = await import('./surfaces/result');
    controller = mountResultCard(root, ctx);
  }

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
  void boot().then(async ({ bridge, surface }) => {
    if (import.meta.env.DEV && !bridge.hosted) {
      const { attachMockHost } = await import('./preview/mock-host');
      attachMockHost(bridge, surface);
    }
  }).catch((err) => {
    console.error('[margin] failed to load surface', err);
    toast('error', '界面加载失败');
  });
}
