/**
 * Standalone dev-preview host. Only loaded (as its own chunk) when the page
 * runs outside the Rust host, so designers can exercise every surface.
 */
import type { GlossaryEntry, HostToWebMessage, StudioSnapshotMsg, SurfaceId, WebToHostMessage } from '../shared/contract';
import type { HostBridge } from '../shared/ipc';
import { inferAutoTargetLang } from '../shared/format';

const SAMPLE_SRC =
  'KV Cache quantization reduces memory bandwidth pressure during long-context autoregressive decoding while preserving Transformer attention fidelity.';
const SAMPLE_OUT =
  '**KV Cache** 量化可在长上下文自回归解码阶段显著降低显存带宽压力，同时保持 **Transformer** 注意力机制的精度。\n\n- 适用场景：超长上下文推理与高并发批处理\n- 术语保护：`KV Cache`、`Transformer` 已按术语库保留原词';
const QUICK_OUT =
  '**推测解码（Speculative Decoding）**让小型草稿模型一次提出多个候选 `token`，由大型目标模型在单次前向传播中统一校验。\n\n只要接受率保持在高位，端到端延迟即可降低 2–3 倍，且**不会改变输出分布**。';

/** Draw a small captured-slide stand-in so the preview thumbnail looks real. */
function makeThumb(): string {
  const c = document.createElement('canvas');
  c.width = 184;
  c.height = 112;
  const g = c.getContext('2d');
  if (!g) return '';
  g.fillStyle = '#1c2130';
  g.fillRect(0, 0, 184, 112);
  g.fillStyle = '#dde1ea';
  g.fillRect(14, 18, 96, 7);
  g.fillStyle = '#8d95a6';
  [36, 48, 60].forEach((y, i) => g.fillRect(14, y, 150 - i * 24, 4));
  const grad = g.createLinearGradient(14, 0, 150, 0);
  grad.addColorStop(0, '#4f7fe6');
  grad.addColorStop(0.5, '#2fa48f');
  grad.addColorStop(1, '#d9a24f');
  g.fillStyle = grad;
  g.fillRect(14, 80, 136, 12);
  return c.toDataURL('image/png');
}

export function attachMockHost(bridge: HostBridge, surface: SurfaceId): void {
  const params = new URLSearchParams(location.search);
  const failover = params.get('fo') === '1';
  const THUMB = makeThumb() || null;
  const push = (msg: HostToWebMessage, delay = 0): void => {
    setTimeout(() => bridge.receive(msg), delay);
  };

  const stream = (runId: string, full: string, label: string, resolvedTargetLang: string, t0 = 380): void => {
    const chunks = Math.max(6, Math.ceil(full.length / 14));
    for (let i = 1; i <= chunks; i += 1) {
      const text = full.slice(0, Math.ceil((full.length * i) / chunks));
      push({ type: 'resultRunDelta', runId, accumulatedText: text, providerLabel: label, failoverFrom: failover ? 'relay.example.invalid' : null }, t0 + i * 55);
    }
    push(
      {
        type: 'resultRunCompleted',
        runId,
        resolvedTargetLang,
        translatedText: full,
        providerLabel: label,
        elapsedMs: 1184,
        cached: false,
        failoverFrom: failover ? 'relay.example.invalid' : null,
        fallbackNote: failover ? '主通道冷却 48s，已自动兜底' : null,
      },
      t0 + chunks * 55 + 80,
    );
  };

  const studio = makeStudioSnapshot();
  const pushStudio = (delay = 0): void => push({ ...studio, runtime: { ...studio.runtime }, activePanel: params.get('panel') }, delay);

  bridge.onOutgoing(respond);
  // boot() already sent uiReady before this chunk loaded; replay it.
  respond({ type: 'uiReady', surface, generation: 0 });

  function respond(msg: WebToHostMessage): void {
    switch (msg.type) {
      case 'uiReady':
        if (surface === 'result-card') {
          push({
            type: 'resultRunStarted',
            runId: 'demo-1',
            scene: 'region-ocr',
            action: 'translate',
            sourceText: SAMPLE_SRC,
            targetLang: 'auto',
            ocrBadge: 'PP-OCRv6 · 24ms',
            imageToken: 'img-demo',
            imageDataUrl: THUMB,
            imageWidth: 612,
            imageHeight: 64,
            canVision: true,
          }, 60);
          stream('demo-1', SAMPLE_OUT, failover ? 'DeepSeek · deepseek-chat' : 'OpenAI Gateway · gemini-3.5-flash-lite', inferAutoTargetLang(SAMPLE_SRC));
        } else if (surface === 'quick-translate') {
          push({
            type: 'quickInitSnapshot',
            text: 'Speculative decoding lets a small draft model propose several tokens that the large target model verifies in a single forward pass. When the acceptance rate stays high, end-to-end latency drops by 2–3× without changing the output distribution.',
            targetLang: 'auto',
            imageToken: null,
            imageDataUrl: null,
            imageWidth: null,
            imageHeight: null,
            ocrBadge: null,
            autoTrigger: true,
            canVision: true,
          }, 60);
        } else {
          pushStudio(120);
        }
        break;
      case 'runTranslate': {
        push({
          type: 'resultRunStarted',
          runId: msg.runId,
          scene: msg.scene,
          action: msg.action,
          sourceText: msg.text,
          targetLang: msg.targetLang,
          ocrBadge: surface === 'result-card' ? 'PP-OCRv6 · 24ms' : null,
          imageToken: msg.imageToken,
          imageDataUrl: surface === 'result-card' ? THUMB : null,
          imageWidth: surface === 'result-card' ? 612 : null,
          imageHeight: surface === 'result-card' ? 64 : null,
          canVision: true,
        });
        const target = msg.targetLang === 'auto' ? inferAutoTargetLang(msg.text) : msg.targetLang;
        const sample = target === 'en' ? SAMPLE_SRC : surface === 'quick-translate' ? QUICK_OUT : SAMPLE_OUT;
        stream(msg.runId, sample, msg.useVision ? 'OpenAI Gateway · gemini-3.5-pro' : 'OpenAI Gateway · gemini-3.5-flash-lite', target, 300);
        break;
      }
      case 'pasteImageBase64':
        push({
          type: 'quickInitSnapshot',
          text: 'Figure 2 · Attention entropy across decoding steps',
          targetLang: 'auto',
          imageToken: 'img-paste',
          imageDataUrl: null,
          imageWidth: 1280,
          imageHeight: 720,
          ocrBadge: 'PP-OCRv6',
          autoTrigger: false,
          canVision: true,
        }, 650);
        break;
      case 'updateSettings': {
        const p = msg.patch;
        if (p.uiColorMode) {
          studio.uiColorMode = p.uiColorMode;
          const dark = p.uiColorMode === 'night' || (p.uiColorMode === 'system' && matchMedia('(prefers-color-scheme: dark)').matches);
          push({ type: 'themeChanged', dark, mode: p.uiColorMode });
        }
        if (p.routing) studio.routing = p.routing;
        if (p.selection) studio.selection = p.selection;
        if (p.hotkeys) studio.desktop.hotkeys = p.hotkeys;
        if (p.pausedHooks !== undefined) {
          studio.desktop.pausedHooks = p.pausedHooks;
          studio.runtime.hooksPaused = p.pausedHooks;
        }
        const bools = ['browserAutoYield', 'suppressTripleSpaceInSensitiveApps', 'smartClipboardEnabled', 'autoVisionOnEmptyOcr', 'startWithWindows'] as const;
        for (const b of bools) if (p[b] !== undefined) studio.desktop[b] = p[b]!;
        if (p.ocrIdleUnloadSecs) studio.desktop.ocrIdleUnloadSecs = p.ocrIdleUnloadSecs;
        if (p.webviewIdleDisposeSecs) studio.desktop.webviewIdleDisposeSecs = p.webviewIdleDisposeSecs;
        if (p.desktopStyleGuide !== undefined) studio.desktop.desktopStyleGuide = p.desktopStyleGuide || null;
        if (surface === 'studio') pushStudio(80);
        break;
      }
      case 'updateProviderFallback': {
        const prov = studio.providers.find((x) => x.id === msg.providerId);
        if (prov) {
          prov.fallbackProviderId = msg.fallbackProviderId;
          if (msg.thinkingPolicy) prov.thinkingPolicy = msg.thinkingPolicy;
          if (msg.enabled !== null) prov.enabled = msg.enabled;
        }
        pushStudio(80);
        break;
      }
      case 'testProvider': {
        const ok = msg.providerId !== 'relay';
        push({ type: 'providerTestResult', providerId: msg.providerId, ok, latencyMs: ok ? 842 : 0, message: ok ? 'HTTP 200 · 首字 0.84s' : '冷却中 · 连续 3 次超时' }, 900);
        break;
      }
      case 'saveGlossaryTerm':
        studio.glossary = [msg.entry, ...studio.glossary.filter((g) => g.k !== msg.entry.k)];
        if (surface === 'studio') pushStudio(120);
        break;
      case 'deleteGlossaryTerm':
        studio.glossary = studio.glossary.filter((g) => !(g.k === msg.k && (g.domain ?? null) === (msg.domain ?? null)));
        pushStudio(120);
        break;
      case 'previewImportJson':
      case 'pickImportFile':
        push({ type: 'importPreviewReady', rawJson: msg.type === 'previewImportJson' ? msg.rawJson : '{"version":"2.4.6"}', diff: demoDiff() }, 700);
        break;
      case 'confirmImportJson':
        studio.desktop.lastSyncAtUtc = new Date().toISOString();
        studio.desktop.lastSyncWebVersion = '2.4.6';
        push({ type: 'importApplied', ok: true, message: `已应用 9 项变更 · 已备份当前配置${msg.allowEndpointChange ? '' : ' · 接口地址保持不变'}` }, 900);
        pushStudio(1000);
        break;
      case 'clearCache':
        studio.runtime.cacheBytes = 0;
        push({ type: 'toast', level: 'ok', message: '已清除加密缓存' }, 200);
        pushStudio(240);
        break;
      case 'closeSurface':
      case 'minimizeSurface':
        push({ type: 'toast', level: 'info', message: msg.type === 'closeSurface' ? '预览模式：宿主将关闭此窗口' : '预览模式：宿主将最小化此窗口' });
        break;
      case 'triggerRegionCapture':
        push({ type: 'toast', level: 'info', message: '预览模式：宿主将开始屏幕框选' });
        break;
      default:
        break;
    }
  }
}

function demoDiff() {
  return {
    sourceLabel: 'Chrome · Margin v2.4.6',
    schemaVersion: 2,
    providersAdded: 2,
    providersUpdated: 0,
    routingChanged: 1,
    glossaryAdded: 6,
    glossaryUpdated: 0,
    conflicts: 0,
    hasSecrets: true,
    endpointChangeWarnings: ['gateway: gateway.example.invalid/v1 → gateway.example.invalid/v2'],
    unsupportedFields: ['subtitle.style'],
    rows: [
      { kind: 'add', category: 'provider', label: 'relay.example.invalid · 主通道', detail: 'sk-••••7a21 · DPAPI' },
      { kind: 'add', category: 'provider', label: 'DeepSeek · 备用', detail: 'sk-••••9c4f · DPAPI' },
      { kind: 'mod', category: 'routing', label: '输入译写', detail: 'gpt-5-mini → gpt-6-luna' },
      ...['KV Cache', 'Transformer', 'RoPE', 'MoE', 'FlashAttention', 'Speculative Decoding'].map((k) => ({ kind: 'add', category: 'glossary', label: k, detail: '保留原词' })),
      { kind: 'same', category: 'routing', label: '划词 / 框选路由 · 视觉模型 · 领域提示词', detail: '' },
    ],
  };
}

function makeStudioSnapshot(): StudioSnapshotMsg {
  const now = Date.now();
  const glossary: GlossaryEntry[] = [
    { k: 'KV Cache', v: '', domain: 'AI', enabled: true },
    { k: 'Transformer', v: '', domain: 'AI', enabled: true },
    { k: 'Speculative Decoding', v: '推测解码', domain: 'AI', enabled: true },
    { k: 'rollout', v: '上线', domain: null, enabled: true },
    { k: 'FlashAttention', v: '', domain: 'AI', enabled: true },
  ];
  return {
    type: 'studioSnapshot',
    selection: { enabled: true, triggerMode: 'icon' },
    runtime: {
      pid: 4242,
      version: '2.0.0',
      hostMode: 'tray',
      connectedWinshun: true,
      workingSetMb: 14.2,
      ocrEngineLabel: 'PP-OCRv6',
      ocrLoaded: false,
      cacheBytes: 1_887_436,
      hooksActive: true,
      hooksPaused: false,
      browserAutoYield: true,
      updatedAtUtc: new Date(now).toISOString(),
    },
    uiColorMode: 'system',
    targetLang: 'zh-CN',
    routing: { webpage: 'gateway', input: 'gateway-luna', subtitle: 'inherit', hover: 'inherit', selection: 'gateway', pdf: 'inherit', image: 'inherit' },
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
      lastSyncAtUtc: new Date(now - 3 * 86_400_000).toISOString(),
      lastSyncWebVersion: '2.4.6',
      pausedHooks: false,
    },
    providers: [
      { id: 'gateway', name: 'OpenAI Gateway', preset: 'openai', protocol: 'openai-chat', enabled: true, baseUrlDisplay: 'gateway.example.invalid/v1', model: 'gemini-3.5-flash-lite', models: [], fallbackProviderId: 'deepseek', maskedKey: 'sk-••••3e1b', keyCount: 2, supportsVision: true, thinkingPolicy: { mode: 'low' }, circuit: { state: 'closed' } },
      { id: 'gateway-luna', name: 'Gateway · luna', preset: 'openai', protocol: 'openai-chat', enabled: true, baseUrlDisplay: 'gateway.example.invalid/v1', model: 'gpt-6-luna', models: [], fallbackProviderId: 'deepseek', maskedKey: 'sk-••••3e1b', keyCount: 1, supportsVision: false, thinkingPolicy: { mode: 'provider-default' }, circuit: { state: 'closed' } },
      { id: 'relay', name: 'relay.example.invalid', preset: 'custom', protocol: 'openai-chat', enabled: true, baseUrlDisplay: 'relay.example.invalid/v1', model: 'gemini-3.5-flash', models: [], fallbackProviderId: 'gateway-luna', maskedKey: 'sk-••••7a21', keyCount: 1, supportsVision: true, thinkingPolicy: { mode: 'disabled' }, circuit: { state: 'cooling', untilEpochMs: now + 48_000, remainingSecs: 48, reason: '连续 3 次超时' } },
      { id: 'deepseek', name: 'DeepSeek', preset: 'deepseek', protocol: 'openai-chat', enabled: true, baseUrlDisplay: 'api.deepseek.com', model: 'deepseek-chat', models: [], fallbackProviderId: null, maskedKey: 'sk-••••9c4f', keyCount: 1, supportsVision: false, thinkingPolicy: { mode: 'provider-default' }, circuit: { state: 'closed' } },
    ],
    healthCards: [
      { slotLabel: '主服务', providerId: 'gateway', providerName: 'OpenAI Gateway', model: 'gemini-3.5-flash-lite', fallbackLabel: 'DeepSeek', circuit: { state: 'closed' }, p50Ms: 1184, recentLatenciesMs: [950, 1184, 1210], statusSummary: '流畅' },
      { slotLabel: '划词', providerId: 'gateway', providerName: 'OpenAI Gateway', model: 'gemini-3.5-flash-lite', fallbackLabel: 'DeepSeek', circuit: { state: 'closed' }, p50Ms: 1200, recentLatenciesMs: [980, 1100, 1020, 1240, 960, 1080, 1320, 1120, 1010, 990, 1210, 1130, 1060, 1200, 1110, 1040], statusSummary: '流畅' },
      { slotLabel: '输入', providerId: 'gateway-luna', providerName: 'OpenAI Gateway', model: 'gpt-6-luna', fallbackLabel: 'DeepSeek', circuit: { state: 'closed' }, p50Ms: 2100, recentLatenciesMs: [1800, 2000, 2200, 1900, 2100, 2400, 2000, 1900, 2300, 2100, 2000, 2200], statusSummary: '正常' },
      { slotLabel: '图片', providerId: 'relay', providerName: 'relay.example.invalid', model: 'gemini-3.5-flash', fallbackLabel: 'DeepSeek', circuit: { state: 'cooling', untilEpochMs: now + 48_000, remainingSecs: 48, reason: '连续 3 次超时' }, p50Ms: null, recentLatenciesMs: [], statusSummary: '冷却后半开探测' },
    ],
    todayStats: { totalRuns: 1284, selectionRuns: 783, inputRuns: 491, avgLatencyMs: 1400, glossaryHits: 312, glossaryKeepOriginalHits: 204, failoverCount: 3 },
    glossary,
    activePanel: null,
  };
}
