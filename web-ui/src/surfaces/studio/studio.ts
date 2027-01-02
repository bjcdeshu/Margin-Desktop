import type { HostToWebMessage, StudioSnapshotMsg, SurfaceContext, SurfaceController } from '../../shared/contract';
import { toast } from '../../shared/controls';
import { h } from '../../shared/dom';
import { fmtMb } from '../../shared/format';
import { icon } from '../../shared/icons';
import { closeMenus } from '../../shared/menu';
import { refreshAllSegs } from '../../shared/seg';
import { createGlossaryPanel } from './glossary';
import { createHomePanel } from './home';
import { createPrefsPanel } from './prefs';
import { createRoutesPanel } from './routes';
import { createSyncPanel } from './sync';
import { PANELS, normalizePanel, type Panel, type PanelId, type StudioEnv, type StudioStore } from './types';
import './studio.css';

export function mountStudio(root: HTMLElement, ctx: SurfaceContext, initialPanel?: string | null): SurfaceController {
  const store: StudioStore = { snapshot: null, snapshotAt: Date.now(), pendingPreview: null };
  let active: PanelId = normalizePanel(initialPanel) ?? 'home';
  let lastHostPanel: string | null = null;

  const env: StudioEnv = {
    send: ctx.send,
    store,
    goto: (id, opts) => select(id, opts),
    repaint: () => {
      for (const p of Object.values(panels)) p.repaint?.();
      paintBadge();
    },
  };

  const panels: Record<PanelId, Panel> = {
    home: createHomePanel(env),
    route: createRoutesPanel(env),
    keys: createPrefsPanel(env),
    terms: createGlossaryPanel(env),
    sync: createSyncPanel(env),
  };

  // ---------- Rail ----------
  const indicator = h('span', { class: 'nav-ind', attrs: { 'aria-hidden': 'true' } });
  const syncBadge = h('span', { class: 'badge' });
  syncBadge.hidden = true;
  const navButtons = PANELS.map((p) =>
    h(
      'button',
      {
        class: 'nav-btn',
        attrs: { type: 'button', role: 'tab', 'aria-controls': `panel-${p.id}` },
        data: { panel: p.id },
        on: { click: () => select(p.id) },
      },
      icon(p.icon),
      h('span', { text: p.label }),
      p.id === 'sync' ? syncBadge : null,
    ),
  );
  const nav = h('nav', { class: 'nav', attrs: { role: 'tablist', 'aria-label': 'Studio 导航', 'aria-orientation': 'vertical' } }, indicator, ...navButtons);
  nav.addEventListener('keydown', (e) => {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
    e.preventDefault();
    const idx = PANELS.findIndex((p) => p.id === active);
    const next = PANELS[(idx + (e.key === 'ArrowDown' ? 1 : -1) + PANELS.length) % PANELS.length]!;
    select(next.id);
    navButtons.find((b) => b.dataset.panel === next.id)?.focus();
  });

  const memVal = h('span', { text: '—' });
  const verVal = h('span', { text: '—' });
  const captureKey = h('kbd');
  const capture = h(
    'button',
    {
      class: 'rail-capture',
      attrs: { type: 'button', disabled: true },
      on: { click: () => ctx.send({ type: 'triggerRegionCapture' }) },
    },
    icon('scan'),
    '框选翻译',
    captureKey,
  );
  const hostStatus = h('div', { class: 'rail-status' });
  const rail = h(
    'aside',
    { class: 'rail' },
    h('div', { class: 'rail-brand' }, h('div', { class: 'wm', text: 'Margin Studio' }), h('div', { class: 's', text: '桌面翻译引擎' })),
    nav,
    h('div', { class: 'rail-tools' }, h('div', { class: 'rail-label', text: '快捷操作' }), capture),
    h(
      'div',
      { class: 'rail-foot' },
      hostStatus,
      h('div', { class: 'r' }, h('span', { text: '当前内存', attrs: { title: '控制台开启时包含界面开销，空载常驻约 16 MB' } }), memVal),
      h('div', { class: 'r' }, h('span', { text: '版本' }), verVal),
    ),
  );

  // ---------- Main ----------
  const loading = h('div', { class: 'st-loading' }, h('i', { class: 'att-spin' }), h('span', { text: '正在连接 Margin 核心…' }));
  const main = h('main', { class: 'st-main' }, loading);
  for (const [id, p] of Object.entries(panels)) {
    p.el.id = `panel-${id}`;
    p.el.setAttribute('role', 'tabpanel');
    p.el.hidden = true;
    main.appendChild(p.el);
  }

  const closeBtn = h('button', { class: 'icon-btn st-close', attrs: { type: 'button', title: '关闭', 'aria-label': '关闭' }, on: { click: () => ctx.send({ type: 'closeSurface', surface: ctx.surface }) } }, icon('x'));
  const dragStrip = h('div', {
    class: 'st-drag',
    on: {
      mousedown: (e) => {
        if (e.button !== 0) return;
        e.preventDefault();
        ctx.send({ type: 'startDragSurface', surface: ctx.surface });
      },
    },
  });

  const el = h('section', { class: 'surface surface-studio', attrs: { 'aria-label': 'Margin Studio' } }, rail, h('div', { class: 'st-right' }, dragStrip, closeBtn, main));
  root.replaceChildren(el);

  function placeIndicator(animate = true): void {
    const btn = navButtons.find((b) => b.dataset.panel === active);
    if (!btn || !btn.offsetHeight) return;
    if (!animate) indicator.style.transition = 'none';
    indicator.style.transform = `translateY(${btn.offsetTop + (btn.offsetHeight - 16) / 2}px)`;
    if (!animate) {
      void indicator.offsetWidth;
      indicator.style.transition = '';
    }
  }

  function select(id: PanelId, opts?: { focus?: string }): void {
    active = id;
    closeMenus();
    for (const b of navButtons) {
      const on = b.dataset.panel === id;
      b.classList.toggle('on', on);
      b.setAttribute('aria-selected', String(on));
      b.tabIndex = on ? 0 : -1;
    }
    for (const [pid, p] of Object.entries(panels)) p.el.hidden = !store.snapshot || pid !== id;
    main.scrollTop = 0;
    placeIndicator(true);
    panels[id].onShow?.(opts);
    refreshAllSegs();
  }

  function paintBadge(): void {
    const n = store.pendingPreview?.diff.rows.filter((r) => r.kind !== 'same').length ?? 0;
    syncBadge.hidden = !n;
    syncBadge.textContent = String(n);
  }

  function applySnapshot(s: StudioSnapshotMsg): void {
    const first = !store.snapshot;
    store.snapshot = s;
    store.snapshotAt = Date.now();
    loading.hidden = true;
    capture.disabled = false;
    captureKey.textContent = s.desktop.hotkeys.regionTranslate;
    captureKey.hidden = !captureKey.textContent;
    capture.title = captureKey.hidden ? '框选翻译' : `框选翻译 · ${captureKey.textContent}`;
    hostStatus.replaceChildren(h('i', { class: 'dot ok' }), s.runtime.connectedWinshun ? 'Win顺 已连接' : '独立托盘');
    memVal.textContent = fmtMb(s.runtime.workingSetMb);
    verVal.textContent = s.runtime.version.replace(/^v?/, 'v');
    for (const p of Object.values(panels)) p.update(s);
    const hostPanel = normalizePanel(s.activePanel);
    if (hostPanel && s.activePanel !== lastHostPanel) {
      lastHostPanel = s.activePanel;
      select(hostPanel);
    } else if (first) select(active);
  }

  const timer = window.setInterval(() => {
    const now = Date.now();
    for (const p of Object.values(panels)) p.tick?.(now);
  }, 1000);
  const onResize = (): void => placeIndicator(false);
  window.addEventListener('resize', onResize);

  select(active);
  requestAnimationFrame(() => placeIndicator(false));

  return {
    el,
    handle(msg: HostToWebMessage) {
      switch (msg.type) {
        case 'studioSnapshot':
          applySnapshot(msg);
          break;
        case 'importPreviewReady':
          panels.sync.handle?.(msg);
          if (active !== 'sync') select('sync');
          break;
        case 'importApplied':
          panels.sync.handle?.(msg);
          break;
        case 'providerTestResult':
          panels.route.handle?.(msg);
          break;
        case 'themeChanged':
          panels.keys.handle?.(msg);
          break;
        case 'toast':
          toast(msg.level, msg.message);
          panels.sync.handle?.(msg);
          break;
        default:
          break;
      }
    },
    destroy() {
      clearInterval(timer);
      window.removeEventListener('resize', onResize);
      closeMenus();
    },
  };
}
