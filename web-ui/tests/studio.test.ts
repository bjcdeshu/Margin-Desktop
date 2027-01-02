import { readFileSync } from 'node:fs';
import { afterEach, describe, expect, it } from 'vitest';
import type { StudioSnapshotMsg, SurfaceController, SyncPreviewDiff } from '../src/shared/contract';
import { acceleratorFromEvent } from '../src/surfaces/studio/prefs';
import { mountStudio } from '../src/surfaces/studio/studio';
import { changeCount, groupRows } from '../src/surfaces/studio/sync';
import { normalizePanel, remainingCooldown } from '../src/surfaces/studio/types';
import { byText, click, flush, harness } from './helpers';

let ctl: SurfaceController | null = null;
afterEach(() => {
  ctl?.destroy();
  ctl = null;
});

const RAW_SECRET = 'sk-live-THIS-MUST-NEVER-RENDER-1234567890';

function snapshot(over: Partial<StudioSnapshotMsg> = {}): StudioSnapshotMsg {
  const now = Date.now();
  return {
    type: 'studioSnapshot',
    selection: { enabled: true, triggerMode: 'icon' },
    runtime: { pid: 1, version: '2.0.0', hostMode: 'tray', connectedWinshun: true, workingSetMb: 14.2, ocrEngineLabel: 'PP-OCRv6', ocrLoaded: false, cacheBytes: 1_887_436, hooksActive: true, hooksPaused: false, browserAutoYield: true, updatedAtUtc: new Date(now).toISOString() },
    uiColorMode: 'system',
    targetLang: 'zh-CN',
    routing: { webpage: 'gateway', input: 'inherit', subtitle: 'inherit', hover: 'inherit', selection: 'gateway', pdf: 'inherit', image: 'inherit' },
    desktop: {
      browserAutoYield: true,
      suppressTripleSpaceInSensitiveApps: true,
      smartClipboardEnabled: true,
      autoVisionOnEmptyOcr: false,
      startWithWindows: false,
      ocrIdleUnloadSecs: 240,
      webviewIdleDisposeSecs: 180,
      studioIdleDisposeSecs: 60,
      inheritWebStyleGuide: true,
      desktopStyleGuide: null,
      persistEncryptedCache: true,
      readingFontSize: 14.5,
      hotkeys: { regionTranslate: 'Alt+S', directSelection: 'Alt+D', quickWindow: 'Ctrl+Alt+T', inputQuickTranslate: 'Alt+I' },
      lastSyncAtUtc: null,
      lastSyncWebVersion: '2.4.6',
      pausedHooks: false,
    },
    providers: [
      { id: 'gateway', name: 'OpenAI Gateway', preset: 'openai', protocol: 'openai-chat', enabled: true, baseUrlDisplay: 'gateway.example.invalid/v1', model: 'gemini-3.5-flash-lite', models: [], fallbackProviderId: 'deepseek', maskedKey: 'sk-••••3e1b', keyCount: 2, supportsVision: true, thinkingPolicy: { mode: 'low' }, circuit: { state: 'closed' } },
      { id: 'relay', name: 'relay.example.invalid', preset: 'custom', protocol: 'openai-chat', enabled: true, baseUrlDisplay: 'relay.example.invalid/v1', model: 'gemini-3.5-flash', models: [], fallbackProviderId: null, maskedKey: 'sk-••••7a21', keyCount: 1, supportsVision: false, thinkingPolicy: { mode: 'enabled', budgetTokens: 2048 }, circuit: { state: 'cooling', untilEpochMs: now + 48_000, remainingSecs: 48, reason: '连续 3 次超时' } },
      { id: 'deepseek', name: 'DeepSeek', preset: 'deepseek', protocol: 'openai-chat', enabled: false, baseUrlDisplay: 'api.deepseek.com', model: 'deepseek-chat', models: [], fallbackProviderId: null, maskedKey: 'sk-••••9c4f', keyCount: 1, supportsVision: false, thinkingPolicy: { mode: 'provider-default' }, circuit: { state: 'closed' } },
    ],
    healthCards: [
      { slotLabel: '划词 / 框选', providerId: 'gateway', providerName: 'OpenAI Gateway', model: 'gemini-3.5-flash-lite', fallbackLabel: 'DeepSeek', circuit: { state: 'closed' }, p50Ms: 1200, recentLatenciesMs: [900, 1200, 1000], statusSummary: '流畅' },
      { slotLabel: '主通道冷却监控', providerId: 'relay', providerName: 'relay.example.invalid', model: 'gemini-3.5-flash', fallbackLabel: 'OpenAI Gateway · gpt-6-luna', circuit: { state: 'cooling', untilEpochMs: now + 48_000, remainingSecs: 48, reason: '超时' }, p50Ms: null, recentLatenciesMs: [], statusSummary: '' },
    ],
    todayStats: { totalRuns: 0, selectionRuns: 0, inputRuns: 0, avgLatencyMs: null, glossaryHits: 0, glossaryKeepOriginalHits: 0, failoverCount: 0 },
    glossary: [
      { k: 'KV Cache', v: '', domain: 'AI', enabled: true },
      { k: 'rollout', v: '上线', domain: null, enabled: true },
    ],
    activePanel: null,
    ...over,
  };
}

const diff: SyncPreviewDiff = {
  sourceLabel: 'Chrome · Margin v2.4.6',
  schemaVersion: 2,
  providersAdded: 1,
  providersUpdated: 0,
  routingChanged: 1,
  glossaryAdded: 1,
  glossaryUpdated: 0,
  conflicts: 0,
  hasSecrets: true,
  endpointChangeWarnings: ['gateway: v1 → v2'],
  unsupportedFields: [],
  rows: [
    { kind: 'add', category: 'provider', label: 'DeepSeek · 备用', detail: 'sk-••••9c4f' },
    { kind: 'mod', category: 'routing', label: '输入译写', detail: 'gpt-5-mini → gpt-6-luna' },
    { kind: 'add', category: 'glossary', label: 'RoPE', detail: '保留原词' },
    { kind: 'same', category: 'routing', label: '视觉模型', detail: '' },
  ],
};

function setup(panel?: string) {
  const t = harness('studio');
  ctl = mountStudio(t.root, t.ctx, panel);
  return { ...t, ctl };
}

const visiblePanel = (root: HTMLElement) => Array.from(root.querySelectorAll<HTMLElement>('.panel')).find((p) => !p.hidden);

describe('Margin Studio', () => {
  it('labels the working set as current memory and explains the open Studio overhead', () => {
    const t = setup();
    t.ctl.handle(snapshot());
    const label = byText(t.root, '.rail-foot span', '当前内存')!;
    expect(label.title).toContain('空载常驻约 16 MB');
    expect(label.parentElement?.textContent).toContain('14.2 MB');
  });

  it('uses a compact rail and four routing tiles at 960 × 640', () => {
    const style = document.createElement('style');
    style.textContent = readFileSync('src/surfaces/studio/studio.css', 'utf8');
    const t = setup('route');
    t.root.append(style);
    t.root.style.cssText = 'width: 960px; height: 640px;';
    const s = snapshot();
    t.ctl.handle(s);
    expect(getComputedStyle(t.root.querySelector('.rail')!).width).toBe('192px');
    const capture = t.root.querySelector<HTMLButtonElement>('.rail-capture')!;
    expect(capture.textContent).toContain('框选翻译');
    expect(capture.querySelector('kbd')?.textContent).toBe('Alt+S');
    expect(t.root.querySelector('.rail-status')?.textContent).toBe('Win顺 已连接');
    click(capture);
    expect(t.all('triggerRegionCapture')).toEqual([{ type: 'triggerRegionCapture' }]);
    s.runtime.connectedWinshun = false;
    s.desktop.hotkeys.regionTranslate = 'Ctrl+F9';
    t.ctl.handle(s);
    expect(capture.querySelector('kbd')?.textContent).toBe('Ctrl+F9');
    expect(t.root.querySelector('.rail-status')?.textContent).toBe('独立托盘');
    const grid = visiblePanel(t.root)!.querySelector('.routing-grid')!;
    expect(getComputedStyle(grid).gridTemplateColumns).toBe('repeat(2, minmax(0, 1fr))');
    expect(grid.querySelectorAll(':scope > .bento > .route-select')).toHaveLength(4);
  });

  it('shows the updated idle memory estimate and the short-list glossary tip', () => {
    const t = setup('keys');
    const s = snapshot();
    t.ctl.handle(s);
    expect(visiblePanel(t.root)?.textContent).toContain('登录 Windows 后常驻托盘，空载仅占约 16 MB 内存');
    click(t.root.querySelector('.nav-btn[data-panel="terms"]'));
    const tip = visiblePanel(t.root)!.querySelector<HTMLElement>('.gl-tip')!;
    expect(tip.hidden).toBe(false);
    expect(tip.textContent).toContain('留空译法即保留原词');
    t.ctl.handle({ ...s, glossary: Array.from({ length: 6 }, (_, i) => ({ k: String(i), v: '' })) });
    expect(tip.hidden).toBe(true);
  });

  it('shows the local sync guide only outside preview and restores it on discard', () => {
    const t = setup('sync');
    t.ctl.handle(snapshot());
    const guide = visiblePanel(t.root)!.querySelector<HTMLElement>('.sync-guide')!;
    expect(guide.hidden).toBe(false);
    expect(guide.querySelectorAll('section')).toHaveLength(2);
    expect(guide.querySelectorAll('ol li')).toHaveLength(3);
    for (const text of ['迁移与诊断', 'settings.json.bak', 'DPAPI', 'com.margin.desktop', '不经云端', '双重确认']) {
      expect(guide.textContent).toContain(text);
    }
    t.ctl.handle({ type: 'importPreviewReady', diff, rawJson: '{}' });
    expect(guide.hidden).toBe(true);
    click(t.root.querySelector('.nav-btn[data-panel="home"]'));
    expect(visiblePanel(t.root)?.querySelector('.sync-note')?.textContent).toContain('3 项变更待确认');
    click(byText(t.root, '.sync-note .link', '查看并确认'));
    expect(visiblePanel(t.root)?.dataset.panel).toBe('sync');
    expect(guide.hidden).toBe(true);
    click(byText(t.root, '.apply-bar .ghost-btn', '放弃'));
    expect(guide.hidden).toBe(false);
  });

  it.each([
    [1, 0, 0, '划词 0 · 输入 0 · 快翻 1'],
    [8, 2, 3, '划词 2 · 输入 3 · 快翻 3'],
    [5, 2, 3, '划词 2 · 输入 3'],
    [4, 2, 3, '划词 2 · 输入 3'],
  ] as const)('breaks down %i total runs with %i selections and %i inputs', (totalRuns, selectionRuns, inputRuns, expected) => {
    const t = setup();
    const s = snapshot();
    t.ctl.handle({ ...s, todayStats: { ...s.todayStats, totalRuns, selectionRuns, inputRuns } });
    expect(byText(t.root, '.kpi', '译写次数')?.querySelector('.k-s')?.textContent).toBe(expected);
  });

  it('shows a connecting state until the first snapshot', () => {
    const t = setup();
    expect(t.root.querySelector<HTMLElement>('.st-loading')!.hidden).toBe(false);
    expect(visiblePanel(t.root)).toBeUndefined();
    t.ctl.handle(snapshot());
    expect(t.root.querySelector<HTMLElement>('.st-loading')!.hidden).toBe(true);
    expect(visiblePanel(t.root)?.dataset.panel).toBe('home');
  });

  it('home renders honest empty KPIs: — for null latency, never a fake 0', () => {
    const t = setup();
    t.ctl.handle(snapshot());
    const kpi = byText(t.root, '.kpi', '平均响应')!;
    expect(kpi.querySelector('.big')?.textContent).toBe('—');
    expect(kpi.textContent).toContain('暂无样本');
    expect(kpi.querySelector('.scale')).toBeNull();
    const cooling = byText(t.root, '.ch-card', '主通道冷却监控')!;
    expect(cooling.querySelector('.status')?.textContent).toMatch(/冷却中 · 4[78]s/);
    expect(cooling.textContent).toContain('自动兜底');
  });

  it('home renders live status pills and a real latency when present', () => {
    const t = setup();
    t.ctl.handle(snapshot({ todayStats: { totalRuns: 1284, selectionRuns: 783, inputRuns: 501, avgLatencyMs: 1400, glossaryHits: 312, glossaryKeepOriginalHits: 204, failoverCount: 3 } }));
    expect(t.root.querySelector('.st-pills')?.textContent).toContain('已连接 Win顺 · 14.2 MB');
    expect(t.root.querySelector('.st-pills')?.textContent).toContain('PP-OCRv6');
    const kpi = byText(t.root, '.kpi', '平均响应')!;
    expect(kpi.querySelector('.big')?.textContent).toBe('1.4s');
    expect(byText(t.root, '.kpi', '译写次数')!.querySelector('.big')?.textContent).toBe('1,284');
  });

  it('routes panel shows masked keys only, never raw secrets', () => {
    const t = setup('route');
    const snap = snapshot();
    // Even if a raw secret sneaks into an unrelated field, it must not be rendered from key fields.
    (snap.providers[0] as unknown as Record<string, unknown>).apiKeys = [RAW_SECRET];
    t.ctl.handle(snap);
    const text = t.root.textContent ?? '';
    expect(text).toContain('sk-••••3e1b ×2');
    expect(text).toContain('sk-••••7a21');
    expect(text).not.toContain(RAW_SECRET);
  });

  it('routing change sends the full SceneRoutingConfig', async () => {
    const t = setup('route');
    t.ctl.handle(snapshot());
    const select = t.root.querySelector<HTMLButtonElement>('button[aria-label="输入译写 通道"]')!;
    click(select);
    await flush();
    const option = Array.from(document.querySelectorAll<HTMLButtonElement>('.menu-item')).find((b) => b.dataset.value === 'deepseek')!;
    click(option);
    expect(t.last('updateSettings')).toEqual({
      type: 'updateSettings',
      patch: { routing: { webpage: 'gateway', input: 'deepseek', subtitle: 'inherit', hover: 'inherit', selection: 'gateway', pdf: 'inherit', image: 'inherit' } },
    });
  });

  it('fallback / thinking / enable edits map to updateProviderFallback without clobbering', async () => {
    const t = setup('route');
    t.ctl.handle(snapshot());
    const row = t.root.querySelector<HTMLElement>('[data-provider="deepseek"]')!;
    click(row.querySelector('.switch'));
    expect(t.last('updateProviderFallback')).toEqual({ type: 'updateProviderFallback', providerId: 'deepseek', fallbackProviderId: null, thinkingPolicy: null, enabled: true });

    const gateway = t.root.querySelector<HTMLElement>('[data-provider="gateway"]')!;
    click(gateway.querySelector('button[aria-label="OpenAI Gateway 思考策略"]'));
    await flush();
    click(Array.from(document.querySelectorAll<HTMLButtonElement>('.menu-item')).find((b) => b.dataset.value === 'disabled'));
    expect(t.last('updateProviderFallback')).toEqual({ type: 'updateProviderFallback', providerId: 'gateway', fallbackProviderId: 'deepseek', thinkingPolicy: { mode: 'disabled' }, enabled: null });
  });

  it('测试连通 sends testProvider and renders the live result', () => {
    const t = setup('route');
    t.ctl.handle(snapshot());
    const row = t.root.querySelector<HTMLElement>('[data-provider="gateway"]')!;
    click(byText(row, '.ghost-btn', '测试连通'));
    expect(t.last('testProvider')).toEqual({ type: 'testProvider', providerId: 'gateway' });
    t.ctl.handle({ type: 'providerTestResult', providerId: 'gateway', ok: true, latencyMs: 842, message: 'HTTP 200' });
    expect(row.querySelector('.test-out')?.textContent).toBe('连通 · 842ms');
  });

  it('import is a strict two-step Preview → Confirm flow', async () => {
    const t = setup('sync');
    t.ctl.handle(snapshot());
    click(byText(t.root, '.ghost-btn', '粘贴 JSON'));
    const paste = t.root.querySelector<HTMLTextAreaElement>('.field.paste')!;
    paste.value = '{"providers":{}}';
    paste.dispatchEvent(new Event('input'));
    click(byText(t.root, '.btn-primary', '预览变更'));
    expect(t.last('previewImportJson')).toEqual({ type: 'previewImportJson', rawJson: '{"providers":{}}' });
    expect(t.root.querySelector<HTMLElement>('.sync-guide')!.hidden).toBe(true);
    expect(t.last('confirmImportJson')).toBeUndefined();

    t.ctl.handle({ type: 'importPreviewReady', diff, rawJson: '{"providers":{},"normalized":true}' });
    expect(t.root.textContent).toContain('接口地址将被修改');
    expect(t.root.querySelectorAll('.drow')).toHaveLength(4);
    expect(t.root.querySelector('.nav-btn[data-panel="sync"] .badge')?.textContent).toBe('3');
    expect(t.last('confirmImportJson')).toBeUndefined();

    click(byText(t.root, '.btn-primary', '确认应用 3 项变更'));
    // Endpoint warnings present → neither endpoint override nor key transfer is on by default.
    expect(t.last('confirmImportJson')).toEqual({ type: 'confirmImportJson', rawJson: '{"providers":{},"normalized":true}', preserveCredentials: false, allowEndpointChange: false });

    t.ctl.handle({ type: 'importApplied', ok: true, message: '已应用 3 项变更' });
    expect(t.root.querySelector('.apply-result')?.textContent).toContain('已应用 3 项变更');
    expect(t.root.querySelector('.diff-list')).toBeNull();
    expect(t.root.querySelector<HTMLElement>('.sync-guide')!.hidden).toBe(false);
  });

  it('endpoint changes require an explicit opt-in switch', () => {
    const t = setup('sync');
    t.ctl.handle(snapshot());
    t.ctl.handle({ type: 'importPreviewReady', diff, rawJson: '{}' });
    click(t.root.querySelector('button[aria-label="允许覆盖接口地址"]'));
    click(byText(t.root, '.btn-primary', '确认应用'));
    expect(t.last('confirmImportJson')).toMatchObject({ allowEndpointChange: true, preserveCredentials: false });
  });

  it('preserveCredentials defaults to false when endpoint warnings exist and needs its own consent', () => {
    const t = setup('sync');
    t.ctl.handle(snapshot());
    t.ctl.handle({ type: 'importPreviewReady', diff, rawJson: '{}' });
    const keys = t.root.querySelector<HTMLButtonElement>('button[aria-label="同时保留旧密钥到新接口"]')!;
    expect(keys.getAttribute('aria-checked')).toBe('false');
    expect(t.root.querySelector('button[aria-label="保留本机已有密钥"]')).toBeNull();
    expect(t.root.querySelector('.confirm-note')?.textContent).toContain('settings.json.bak');
    click(keys);
    click(t.root.querySelector('button[aria-label="允许覆盖接口地址"]'));
    click(byText(t.root, '.btn-primary', '确认应用'));
    expect(t.last('confirmImportJson')).toMatchObject({ allowEndpointChange: true, preserveCredentials: true });
  });

  it('preserveCredentials stays on by default when no endpoint is redirected', () => {
    const t = setup('sync');
    t.ctl.handle(snapshot());
    t.ctl.handle({ type: 'importPreviewReady', diff: { ...diff, endpointChangeWarnings: [] }, rawJson: '{}' });
    expect(t.root.querySelector('.warn-box')).toBeNull();
    expect(t.root.querySelector('button[aria-label="保留本机已有密钥"]')?.getAttribute('aria-checked')).toBe('true');
    click(byText(t.root, '.btn-primary', '确认应用'));
    expect(t.last('confirmImportJson')).toMatchObject({ allowEndpointChange: false, preserveCredentials: true });
  });

  it('invalid pasted JSON is caught locally and never sent', () => {
    const t = setup('sync');
    t.ctl.handle(snapshot());
    const paste = t.root.querySelector<HTMLTextAreaElement>('.field.paste')!;
    paste.value = '{not json';
    paste.dispatchEvent(new Event('input'));
    click(byText(t.root, '.btn-primary', '预览变更'));
    expect(t.last('previewImportJson')).toBeUndefined();
    expect(t.root.querySelector('.paste-err')?.textContent).toContain('不是有效的 JSON');
  });

  it('home 立即同步 opens the file picker and the sync panel', () => {
    const t = setup();
    t.ctl.handle(snapshot());
    click(byText(t.root, '.sync-card .btn-primary', '立即同步'));
    expect(t.last('pickImportFile')).toEqual({ type: 'pickImportFile' });
    expect(visiblePanel(t.root)?.dataset.panel).toBe('sync');
  });

  it('glossary add/delete use saveGlossaryTerm / deleteGlossaryTerm', () => {
    const t = setup('terms');
    t.ctl.handle(snapshot());
    const form = t.root.querySelector<HTMLFormElement>('.gl-form')!;
    const [k, v] = Array.from(form.querySelectorAll<HTMLInputElement>('input'));
    k!.value = 'MoE';
    k!.dispatchEvent(new Event('input'));
    v!.value = '';
    form.requestSubmit();
    expect(t.last('saveGlossaryTerm')).toEqual({ type: 'saveGlossaryTerm', entry: { k: 'MoE', v: '', caseSensitive: false, enabled: true } });
    expect(t.root.querySelector('.gl-list')?.textContent).toContain('MoE');

    const del = t.root.querySelector<HTMLButtonElement>('button[aria-label="删除 rollout"]')!;
    click(del);
    expect(t.last('deleteGlossaryTerm')).toBeUndefined(); // two-step confirm
    click(t.root.querySelector('button[aria-label="删除 rollout"]'));
    expect(t.last('deleteGlossaryTerm')).toEqual({ type: 'deleteGlossaryTerm', k: 'rollout', domain: null });
  });

  it('deleting a term in one domain keeps the same k in other domains', () => {
    const t = setup('terms');
    t.ctl.handle(
      snapshot({
        glossary: [
          { k: 'kernel', v: '内核', domain: 'OS', enabled: true },
          { k: 'kernel', v: '核函数', domain: 'ML', enabled: true },
        ],
      }),
    );
    click(t.root.querySelector('button[aria-label="删除 kernel · ML"]'));
    click(t.root.querySelector('button[aria-label="删除 kernel · ML"]'));
    expect(t.last('deleteGlossaryTerm')).toEqual({ type: 'deleteGlossaryTerm', k: 'kernel', domain: 'ML' });
    const rows = t.root.querySelectorAll('.gl-list .trow');
    expect(rows).toHaveLength(1);
    expect(rows[0]?.textContent).toContain('内核');
  });

  it('glossary search filters by source, target and domain', () => {
    const t = setup('terms');
    t.ctl.handle(snapshot());
    const search = t.root.querySelector<HTMLInputElement>('.field.search')!;
    search.value = '上线';
    search.dispatchEvent(new Event('input'));
    const rows = t.root.querySelectorAll('.gl-list .trow');
    expect(rows).toHaveLength(1);
    expect(rows[0]?.textContent).toContain('rollout');
  });

  it('theme mode Sliding Pill sends uiColorMode', () => {
    const t = setup('keys');
    t.ctl.handle(snapshot());
    click(t.root.querySelector('.seg-btn[data-value="night"]'));
    expect(t.last('updateSettings')).toEqual({ type: 'updateSettings', patch: { uiColorMode: 'night' } });
  });

  it('reflects the desktop selection mode and patches only its trigger settings', () => {
    const t = setup('keys');
    t.ctl.handle(snapshot({ selection: { enabled: false, triggerMode: 'icon' } }));
    const group = t.root.querySelector('[aria-label="桌面划词触发"]')!;
    const checked = () => group.querySelector('[aria-checked="true"]')?.textContent;
    expect(checked()).toBe('关闭');
    t.ctl.handle(snapshot({ selection: { enabled: true, triggerMode: 'dot' } }));
    expect(checked()).toBe('小浮条');
    expect(t.last('updateSettings')).toBeUndefined();
    for (const triggerMode of ['instant', 'off', 'icon']) {
      click(group.querySelector(`[data-value="${triggerMode}"]`));
      expect(t.last('updateSettings')).toEqual({ type: 'updateSettings', patch: { selection: { enabled: triggerMode !== 'off', triggerMode } } });
    }
  });

  it('boundary toggles patch the matching DesktopPreferences field', () => {
    const t = setup('keys');
    t.ctl.handle(snapshot());
    click(t.root.querySelector('button[aria-label="OCR 为空自动视觉精翻"]'));
    expect(t.last('updateSettings')).toEqual({ type: 'updateSettings', patch: { autoVisionOnEmptyOcr: true } });
  });

  it('host activePanel deep-links into a panel', () => {
    const t = setup();
    t.ctl.handle(snapshot({ activePanel: 'glossary' }));
    expect(visiblePanel(t.root)?.dataset.panel).toBe('terms');
  });
});

describe('studio helpers', () => {
  it('acceleratorFromEvent requires a modifier and normalises keys', () => {
    expect(acceleratorFromEvent({ key: 't', code: 'KeyT', ctrlKey: true, altKey: true, shiftKey: false, metaKey: false })).toBe('Ctrl+Alt+T');
    expect(acceleratorFromEvent({ key: 's', code: 'KeyS', ctrlKey: false, altKey: false, shiftKey: false, metaKey: false })).toBeNull();
    expect(acceleratorFromEvent({ key: 'F8', code: 'F8', ctrlKey: false, altKey: false, shiftKey: false, metaKey: false })).toBe('F8');
    expect(acceleratorFromEvent({ key: 'Alt', code: 'AltLeft', ctrlKey: false, altKey: true, shiftKey: false, metaKey: false })).toBeNull();
  });

  it('remainingCooldown prefers the epoch deadline', () => {
    const now = 1_000_000;
    expect(remainingCooldown({ state: 'cooling', untilEpochMs: now + 10_500, remainingSecs: 99 }, now, now)).toBe(11);
    expect(remainingCooldown({ state: 'cooling', untilEpochMs: 0, remainingSecs: 30 }, now, now + 5_000)).toBe(25);
    expect(remainingCooldown({ state: 'closed' }, now, now)).toBe(0);
  });

  it('groups diff rows with unchanged rows last', () => {
    const groups = groupRows(diff.rows);
    expect(groups.map((g) => g.category)).toEqual(['provider', 'routing', 'glossary', '__same']);
    expect(changeCount(diff)).toBe(3);
  });

  it('normalizePanel accepts host aliases', () => {
    expect(normalizePanel('glossary')).toBe('terms');
    expect(normalizePanel('hotkeys')).toBe('keys');
    expect(normalizePanel('nope')).toBeNull();
  });
});
