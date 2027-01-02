import type {
  ErrorCode,
  HostToWebMessage,
  ResultRunStartedMsg,
  SurfaceContext,
  SurfaceController,
  TranslationAction,
  TranslationScene,
} from '../shared/contract';
import { actButton, flashButton, iconButton, toast } from '../shared/controls';
import { coalesceFrame, h, isEditable, safeImageSrc, setText, show } from '../shared/dom';
import { fmtMs, languageOptions, targetLangLabel } from '../shared/format';
import { createGlossaryPopover } from '../shared/glossary-popover';
import { icon, swapIcon, type IconName } from '../shared/icons';
import { newRunId } from '../shared/ipc';
import { renderMarkdownInto } from '../shared/markdown';
import { closeMenus, isMenuOpen, openMenu } from '../shared/menu';
import './result.css';

type Status = 'idle' | 'pending' | 'streaming' | 'done' | 'error';

interface RunState {
  runId: string | null;
  scene: TranslationScene;
  action: TranslationAction;
  sourceText: string;
  targetLang: string;
  resolvedTargetLang: string | null;
  ocrBadge: string | null;
  imageToken: string | null;
  imageDataUrl: string | null;
  imageWidth: number | null;
  imageHeight: number | null;
  canVision: boolean;
  status: Status;
  text: string;
  providerLabel: string;
  failoverFrom: string | null;
  fallbackNote: string | null;
  elapsedMs: number | null;
  cached: boolean;
  error: { code: ErrorCode; message: string; retryable: boolean } | null;
}

const ERROR_TITLE: Record<ErrorCode, string> = {
  'auth-denied': '密钥被拒绝',
  'rate-limited': '请求过于频繁',
  'challenge-blocked': '被服务端人机校验拦截',
  'provider-cooling': '通道冷却中',
  timeout: '请求超时',
  cancelled: '已取消',
  'invalid-codec-output': '模型返回格式异常',
  'no-provider': '没有可用通道',
  'vision-unsupported': '当前通道不支持视觉',
  'ocr-unavailable': '本地 OCR 不可用',
  network: '网络异常',
  internal: '内部错误',
};

function titleFor(scene: TranslationScene, action: TranslationAction): { label: string; icon: IconName } {
  if (action === 'explain') return { label: '解释', icon: 'bulb' };
  if (action === 'summarize') return { label: '总结', icon: 'summary' };
  if (scene === 'region-ocr') return { label: '框选直译', icon: 'scan' };
  if (scene === 'vision') return { label: '视觉精翻', icon: 'eye' };
  if (scene === 'input') return { label: '输入译写', icon: 'translate' };
  return { label: '划词直译', icon: 'translate' };
}

export function mountResultCard(root: HTMLElement, ctx: SurfaceContext): SurfaceController {
  const st: RunState = {
    runId: null,
    scene: 'selection',
    action: 'translate',
    sourceText: '',
    targetLang: 'zh-CN',
    resolvedTargetLang: null,
    ocrBadge: null,
    imageToken: null,
    imageDataUrl: null,
    imageWidth: null,
    imageHeight: null,
    canVision: false,
    status: 'idle',
    text: '',
    providerLabel: '',
    failoverFrom: null,
    fallbackNote: null,
    elapsedMs: null,
    cached: false,
    error: null,
  };
  let pinned = false;
  let srcOpen = true;
  let srcTouched = false;
  let lastThumbnail: string | null | undefined;
  let currentIcon: IconName = 'translate';
  const streamFrame = coalesceFrame(render);

  // ---------- Header ----------
  const titleIcon = h('span', { class: 'rc-title-ic' }, icon('translate'));
  const titleText = h('span', { text: '划词直译' });
  const badge = h('span', { class: 'mtag', attrs: { title: '本地识别引擎与耗时' } });
  const langValue = h('b');
  const langBtn = h(
    'button',
    {
      class: 'lang-btn',
      attrs: { type: 'button', 'aria-haspopup': 'listbox', 'aria-expanded': 'false', title: '目标语言' },
      on: {
        click: () => {
          if (langBtn.getAttribute('aria-expanded') === 'true') {
            closeMenus();
            return;
          }
          openMenu(
            langBtn,
            languageOptions('target'),
            st.targetLang,
            (code) => {
              st.targetLang = code;
              st.resolvedTargetLang = null;
              setText(langValue, targetLangLabel(code));
              if (st.sourceText.trim()) rerun({ bypassCache: false });
            },
            { align: 'end', minWidth: 168 },
          );
        },
      },
    },
    '译为 ',
    langValue,
    icon('chev', 'ic sm'),
  );
  const pinBtn = iconButton('pin', '固定 · 失焦不关闭', () => {
    pinned = !pinned;
    pinBtn.classList.toggle('on', pinned);
    pinBtn.setAttribute('aria-pressed', String(pinned));
    ctx.send({ type: 'togglePin', surface: ctx.surface, pinned });
  });
  pinBtn.setAttribute('aria-pressed', 'false');
  const closeBtn = iconButton('x', '关闭 · Esc', () => closeCard());

  const header = h(
    'header',
    {
      class: 'rc-head',
      on: {
        mousedown: (e) => {
          if (e.button !== 0) return;
          if ((e.target as HTMLElement).closest('button, input, textarea, a, .mtag')) return;
          e.preventDefault();
          ctx.send({ type: 'startDragSurface', surface: ctx.surface });
        },
      },
    },
    h('span', { class: 'rc-title' }, titleIcon, titleText),
    badge,
    h('span', { class: 'flex' }),
    langBtn,
    pinBtn,
    closeBtn,
  );

  // ---------- Source (collapsible, no box-in-box) ----------
  const srcHint = h('span', { class: 'rc-src-hint', text: '收起' });
  const srcMeta = h('span', { class: 'rc-src-meta' });
  const srcToggle = h(
    'button',
    {
      class: 'rc-src-toggle',
      attrs: { type: 'button', 'aria-expanded': 'true', 'aria-controls': 'rc-src' },
      on: {
        click: () => {
          srcTouched = true;
          setSrcOpen(!srcOpen);
        },
      },
    },
    h('b', { text: '原文' }),
    srcMeta,
    h('span', { class: 'flex' }),
    srcHint,
    icon('chev', 'ic sm chev'),
  );
  const thumb = h('img', { class: 'rc-thumb', attrs: { alt: '框选区域预览', draggable: 'false' } });
  const srcText = h('p', { class: 'rc-src-text' });
  const srcBox = h(
    'div',
    { class: 'collapse', attrs: { id: 'rc-src' } },
    h('div', { class: 'collapse-inner' }, h('div', { class: 'rc-src-row' }, thumb, srcText)),
  );

  // ---------- Body (Quiet Paper) ----------
  const md = h('div', { class: 'md rc-md', attrs: { 'aria-live': 'polite' } });
  const skel = h('div', { class: 'skel', attrs: { 'aria-label': '正在翻译' } }, h('i'), h('i'), h('i'), h('i'));
  const errBox = h('div', { class: 'err-block' });
  const body = h('article', { class: 'rc-body paper' }, skel, md, errBox);

  // ---------- Footer ----------
  const foPill = h('span', { class: 'fo-pill' }, h('i'), '已切备用通道');
  const meta = h('span', { class: 'rc-meta' });
  const visionBtn = actButton('视觉精翻', 'eye', () => runVision(), 'act accent');
  const glossBtn = actButton('+ 存术语', null, () => {
    const sel = window.getSelection()?.toString() ?? '';
    glossary.show(glossBtn, sel.length <= 120 ? sel : '');
  });
  const retryBtn = actButton('重试', 'retry', () => {
    const svg = retryBtn.querySelector('svg');
    svg?.classList.remove('spin-once');
    void (svg as unknown as HTMLElement | null)?.getBoundingClientRect();
    svg?.classList.add('spin-once');
    rerun({ bypassCache: true });
  });
  const copyBtn = actButton('复制', 'copy', () => copyAll());
  const footer = h(
    'footer',
    { class: 'rc-foot' },
    h('div', { class: 'rc-meta-col' }, foPill, meta),
    visionBtn,
    glossBtn,
    retryBtn,
    copyBtn,
  );

  const grip = h('button', {
    class: 'rc-resize',
    attrs: { type: 'button', 'aria-label': '调整卡片大小' },
    on: {
      mousedown: (e) => {
        if (e.button !== 0) return;
        e.preventDefault();
        ctx.send({ type: 'startResizeSurface', surface: ctx.surface });
      },
    },
  });
  const el = h('section', { class: 'surface surface-result', attrs: { 'aria-label': 'Margin 译文卡片' } }, header, srcToggle, srcBox, body, footer, grip);
  root.replaceChildren(el);
  const glossary = createGlossaryPopover(el, ctx.send, (entry) => toast('ok', entry.v ? `已存术语：${entry.k} → ${entry.v}` : `已存术语：${entry.k}（保留原词）`));

  // ---------- Behaviour ----------
  function setSrcOpen(open: boolean): void {
    srcOpen = open;
    srcToggle.setAttribute('aria-expanded', String(open));
    srcBox.classList.toggle('shut', !open);
    setText(srcHint, open ? '收起' : '展开');
  }

  function closeCard(): void {
    streamFrame.cancel();
    if ((st.status === 'streaming' || st.status === 'pending') && st.runId) {
      ctx.send({ type: 'cancelRun', runId: st.runId });
      st.runId = null;
    }
    ctx.send({ type: 'closeSurface', surface: ctx.surface });
  }

  function copyAll(): void {
    const text = st.text.trim();
    if (!text) return;
    ctx.send({ type: 'copyText', text });
    if (!ctx.hosted) void navigator.clipboard?.writeText(text).catch(() => undefined);
    flashButton(copyBtn, '已复制');
  }

  function rerun(opts: { bypassCache: boolean }): void {
    if (!st.sourceText.trim() && !st.imageToken) return;
    if ((st.status === 'streaming' || st.status === 'pending') && st.runId) ctx.send({ type: 'cancelRun', runId: st.runId });
    const runId = newRunId();
    beginRun(runId);
    ctx.send({
      type: 'runTranslate',
      runId,
      scene: st.scene,
      action: st.action,
      text: st.sourceText,
      sourceLang: 'auto',
      targetLang: st.targetLang,
      imageToken: st.scene === 'vision' ? st.imageToken : null,
      useVision: st.scene === 'vision',
      bypassCache: opts.bypassCache,
    });
  }

  function runVision(): void {
    if (!st.canVision || !st.imageToken) return;
    if ((st.status === 'streaming' || st.status === 'pending') && st.runId) ctx.send({ type: 'cancelRun', runId: st.runId });
    const runId = newRunId();
    st.scene = 'vision';
    beginRun(runId);
    ctx.send({
      type: 'runTranslate',
      runId,
      scene: 'vision',
      action: st.action,
      text: st.sourceText,
      sourceLang: 'auto',
      targetLang: st.targetLang,
      imageToken: st.imageToken,
      useVision: true,
      bypassCache: false,
    });
  }

  function beginRun(runId: string): void {
    st.runId = runId;
    st.resolvedTargetLang = null;
    st.status = 'pending';
    st.text = '';
    st.error = null;
    st.failoverFrom = null;
    st.fallbackNote = null;
    st.elapsedMs = null;
    st.cached = false;
    render();
  }

  function onStarted(m: ResultRunStartedMsg): void {
    st.scene = m.scene;
    st.action = m.action;
    st.sourceText = m.sourceText ?? '';
    st.targetLang = m.targetLang || st.targetLang;
    st.ocrBadge = m.ocrBadge ?? null;
    st.imageToken = m.imageToken ?? null;
    st.imageDataUrl = m.imageDataUrl ?? null;
    st.imageWidth = m.imageWidth ?? null;
    st.imageHeight = m.imageHeight ?? null;
    st.canVision = !!m.canVision;
    st.providerLabel = '';
    // OCR results open by default so the recognised text can be verified;
    // plain selections start collapsed (the user just read that text).
    if (!srcTouched) setSrcOpen(m.scene === 'region-ocr' || m.scene === 'vision' || !!m.imageDataUrl);
    beginRun(m.runId);
  }

  function render(): void {
    // Starts and terminal events render synchronously, superseding queued deltas.
    streamFrame.cancel();
    const t = titleFor(st.scene, st.action);
    setText(titleText, t.label);
    if (t.icon !== currentIcon) {
      swapIcon(titleIcon, t.icon);
      currentIcon = t.icon;
    }
    setText(badge, st.ocrBadge ?? '');
    show(badge, !!st.ocrBadge);
    setText(langValue, targetLangLabel(st.resolvedTargetLang || st.targetLang));

    // source
    const hasSource = !!st.sourceText.trim() || !!st.imageDataUrl;
    show(srcToggle, hasSource);
    show(srcBox, hasSource);
    if (st.imageDataUrl !== lastThumbnail) {
      lastThumbnail = st.imageDataUrl;
      const img = safeImageSrc(lastThumbnail);
      if (img) thumb.src = img;
      else thumb.removeAttribute('src');
      thumb.hidden = !img;
    }
    setText(srcText, st.sourceText);
    const metaBits: string[] = [];
    if (st.imageDataUrl) metaBits.push('识别自截图');
    if (st.imageWidth && st.imageHeight) metaBits.push(`${st.imageWidth} × ${st.imageHeight}`);
    if (!st.imageDataUrl && st.sourceText) metaBits.push(`${st.sourceText.length.toLocaleString('en-US')} 字`);
    setText(srcMeta, metaBits.join(' · '));

    // body
    const waiting = st.status === 'pending' || (st.status === 'streaming' && !st.text);
    show(skel, waiting);
    show(errBox, st.status === 'error');
    show(md, !waiting && st.status !== 'error');
    if (!waiting && st.status !== 'error') {
      renderMarkdownInto(md, st.text);
      if (st.status === 'streaming') {
        const caret = h('span', { class: 'caret', attrs: { 'aria-hidden': 'true' } });
        (md.lastElementChild ?? md).appendChild(caret);
      }
    }
    if (st.status === 'error' && st.error) {
      errBox.replaceChildren(
        icon('alert', 'ic'),
        h(
          'div',
          null,
          h('div', { class: 'err-title', text: ERROR_TITLE[st.error.code] ?? '翻译失败' }),
          h('div', { text: st.error.message }),
          h('div', { class: 'err-code', text: st.error.retryable ? `${st.error.code} · 可重试` : st.error.code }),
        ),
      );
    }
    body.classList.toggle('is-error', st.status === 'error');

    // footer
    show(foPill, !!st.failoverFrom);
    foPill.title = st.failoverFrom ? `主通道 ${st.failoverFrom} 不可用，已自动兜底${st.fallbackNote ? ` · ${st.fallbackNote}` : ''}` : '';
    const metaParts: string[] = [];
    if (st.providerLabel) metaParts.push(st.providerLabel);
    if (st.status === 'done' && st.elapsedMs !== null) metaParts.push(st.cached ? '缓存' : fmtMs(st.elapsedMs));
    if (st.status === 'pending') metaParts.push('连接通道…');
    setText(meta, metaParts.join(' · '));
    meta.title = [metaParts.join(' · '), st.fallbackNote].filter(Boolean).join('\n');
    show(visionBtn, st.canVision && !!st.imageToken && st.scene !== 'vision');
    const busy = st.status === 'pending' || st.status === 'streaming';
    retryBtn.disabled = busy || (!st.sourceText.trim() && !st.imageToken);
    copyBtn.disabled = !st.text.trim();
    glossBtn.disabled = st.status === 'idle';
  }

  // ---------- Keyboard ----------
  const onKey = (e: KeyboardEvent): void => {
    if (e.key === 'Escape') {
      if (isMenuOpen()) return; // menu handles its own Esc
      if (glossary.close()) {
        e.preventDefault();
        return;
      }
      if (!pinned) {
        e.preventDefault();
        closeCard();
      }
      return;
    }
    if ((e.ctrlKey || e.metaKey) && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 'c') {
      if (isEditable(e.target)) return;
      const sel = window.getSelection()?.toString() ?? '';
      if (sel.trim()) return; // native copy of the user's selection
      if (!st.text.trim()) return;
      e.preventDefault();
      copyAll();
    }
  };
  document.addEventListener('keydown', onKey);

  render();

  return {
    el,
    handle(msg: HostToWebMessage) {
      switch (msg.type) {
        case 'resultRunStarted':
          onStarted(msg);
          break;
        case 'resultRunDelta':
          if (msg.runId !== st.runId) return;
          if (st.status === 'done' || st.status === 'error') return;
          st.status = 'streaming';
          st.text = msg.accumulatedText ?? '';
          st.providerLabel = msg.providerLabel ?? st.providerLabel;
          st.failoverFrom = msg.failoverFrom ?? st.failoverFrom;
          streamFrame.schedule();
          break;
        case 'resultRunCompleted':
          if (msg.runId !== st.runId) return;
          st.status = 'done';
          st.resolvedTargetLang = msg.resolvedTargetLang ?? null;
          st.text = msg.translatedText ?? '';
          st.providerLabel = msg.providerLabel ?? st.providerLabel;
          st.failoverFrom = msg.failoverFrom ?? null;
          st.fallbackNote = msg.fallbackNote ?? null;
          st.elapsedMs = msg.elapsedMs;
          st.cached = !!msg.cached;
          render();
          break;
        case 'resultRunFailed':
          if (msg.runId !== st.runId) return;
          st.status = 'error';
          st.error = { code: msg.code, message: msg.message, retryable: msg.retryable };
          st.canVision = !!msg.canVision;
          render();
          break;
        case 'toast':
          toast(msg.level, msg.message);
          break;
        default:
          break;
      }
    },
    destroy() {
      streamFrame.cancel();
      document.removeEventListener('keydown', onKey);
      glossary.close();
      closeMenus();
    },
  };
}
