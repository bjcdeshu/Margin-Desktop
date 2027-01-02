import type { ErrorCode, HostToWebMessage, QuickInitSnapshotMsg, SurfaceContext, SurfaceController } from '../shared/contract';
import { actButton, flashButton, iconButton, kbd, toast } from '../shared/controls';
import { coalesceFrame, h, safeImageSrc, setText, show } from '../shared/dom';
import { fmtMs, inferAutoTargetLang, langLabel, languageOptions, targetLangLabel } from '../shared/format';
import { createGlossaryPopover } from '../shared/glossary-popover';
import { icon } from '../shared/icons';
import { newRunId } from '../shared/ipc';
import { renderMarkdownInto } from '../shared/markdown';
import { closeMenus, isMenuOpen, openMenu } from '../shared/menu';
import './quick.css';

const SOFT_LIMIT = 5000;
const MAX_IMAGE_BYTES = 12 * 1024 * 1024;

type Status = 'idle' | 'pending' | 'streaming' | 'done' | 'error';

interface Attachment {
  previewUrl: string | null;
  token: string | null;
  width: number | null;
  height: number | null;
  badge: string | null;
  bytes: number | null;
  state: 'uploading' | 'ready';
}

/**
 * Read a Blob as bare base64 (no data: prefix). `isCurrent` is checked inside
 * `reader.onload`; a stale read rejects instead of yielding data.
 */
export class StaleReadError extends Error {}

export function blobToBase64(blob: Blob, isCurrent: () => boolean = () => true): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(reader.error ?? new Error('read failed'));
    reader.onload = () => {
      if (!isCurrent()) {
        reject(new StaleReadError('stale paste'));
        return;
      }
      const res = String(reader.result ?? '');
      const comma = res.indexOf(',');
      resolve(comma >= 0 ? res.slice(comma + 1) : res);
    };
    reader.readAsDataURL(blob);
  });
}

export function mountQuickTranslate(root: HTMLElement, ctx: SurfaceContext): SurfaceController {
  let sourceLang = 'auto';
  let targetLang = 'zh-CN';
  let canVision = false;
  let pinned = false;
  let swapped = false;
  let attachment: Attachment | null = null;
  /** Monotonic guard: bumped on every image read, removal and host image update. */
  let pasteSeq = 0;
  const streamFrame = coalesceFrame(renderOut);
  const run = {
    runId: null as string | null,
    resolvedTargetLang: null as string | null,
    status: 'idle' as Status,
    text: '',
    providerLabel: '',
    failoverFrom: null as string | null,
    fallbackNote: null as string | null,
    elapsedMs: null as number | null,
    cached: false,
    error: null as { code: ErrorCode; message: string; retryable: boolean } | null,
    lastRequest: null as { text: string; useVision: boolean } | null,
  };

  // ---------- Header ----------
  const srcLabel = h('span');
  const tgtLabel = h('span');
  const srcChip = h(
    'button',
    { class: 'lang-chip', attrs: { type: 'button', 'aria-haspopup': 'listbox', 'aria-expanded': 'false', title: '源语言' }, on: { click: () => pickLang('source') } },
    srcLabel,
    icon('chev', 'ic sm'),
  );
  const tgtChip = h(
    'button',
    { class: 'lang-chip', attrs: { type: 'button', 'aria-haspopup': 'listbox', 'aria-expanded': 'false', title: '目标语言' }, on: { click: () => pickLang('target') } },
    tgtLabel,
    icon('chev', 'ic sm'),
  );
  const swapBtn = h(
    'button',
    { class: 'swap-btn', attrs: { type: 'button', title: '互换语言', 'aria-label': '互换语言' }, on: { click: () => swapLangs() } },
    icon('swap'),
  );
  const visionBtn = h(
    'button',
    { class: 'ghost-btn accent', attrs: { type: 'button' }, on: { click: () => onVision() } },
    icon('eye', 'ic sm'),
    h('span', { text: '视觉翻译' }),
  );
  const pinBtn = iconButton('pin', '置顶', () => {
    pinned = !pinned;
    pinBtn.classList.toggle('on', pinned);
    pinBtn.setAttribute('aria-pressed', String(pinned));
    ctx.send({ type: 'togglePin', surface: ctx.surface, pinned });
  });
  pinBtn.setAttribute('aria-pressed', 'false');

  const header = h(
    'header',
    {
      class: 'qt-head',
      on: {
        mousedown: (e) => {
          if (e.button !== 0) return;
          if ((e.target as HTMLElement).closest('button, input, textarea, kbd')) return;
          e.preventDefault();
          ctx.send({ type: 'startDragSurface', surface: ctx.surface });
        },
      },
    },
    h('span', { class: 'wordmark', text: 'Margin' }),
    kbd('Ctrl+Alt+T'),
    h('span', { class: 'flex' }),
    h('div', { class: 'lang-swap' }, srcChip, swapBtn, tgtChip),
    h('span', { class: 'flex' }),
    visionBtn,
    h(
      'div',
      { class: 'win-ctl' },
      pinBtn,
      iconButton('minus', '最小化', () => ctx.send({ type: 'minimizeSurface', surface: ctx.surface })),
      iconButton('x', '关闭', () => closeWindow()),
    ),
  );

  // ---------- Source pane ----------
  const input = h('textarea', {
    class: 'qt-input',
    attrs: { spellcheck: 'false', placeholder: '输入或粘贴要翻译的文本 · Ctrl+V 可直接粘贴截图', 'aria-label': '原文' },
  });
  const attThumb = h('img', { class: 'att-thumb', attrs: { alt: '', draggable: 'false' } });
  const attName = h('span', { class: 'att-name', text: '剪贴板图片' });
  const attMeta = h('span', { class: 'att-meta' });
  const attState = h('span', { class: 'att-state' });
  const attach = h(
    'div',
    { class: 'attach', attrs: { role: 'group', 'aria-label': '图片附件' } },
    attThumb,
    attName,
    attMeta,
    attState,
    h('span', { class: 'flex' }),
    iconButton('x', '移除图片', () => removeAttachment()),
  );
  const count = h('b', { text: '0' });
  const counter = h('span', { class: 'count' }, count, ` / ${SOFT_LIMIT.toLocaleString('en-US')}`);
  const clearBtn = h('button', { class: 'ghost-btn', attrs: { type: 'button' }, text: '清空', on: { click: () => clearAll() } });
  const goIconWrap = h('span', { class: 'qt-go-icon', attrs: { 'aria-hidden': 'true' } }, icon('translate', 'ic sm'));
  const goLabel = h('span', { text: '翻译' });
  const goHint = h('kbd', { text: 'Ctrl ↵' });
  const goBtn = h(
    'button',
    {
      class: 'btn-primary',
      attrs: { type: 'button', title: '翻译 · Ctrl+Enter' },
      on: {
        click: () => {
          if (!cancel()) translate();
        },
      },
    },
    goIconWrap,
    goLabel,
    goHint,
  );
  const srcPane = h(
    'section',
    { class: 'qt-src' },
    input,
    attach,
    h('div', { class: 'qt-src-foot' }, counter, h('span', { class: 'flex' }), clearBtn, goBtn),
  );

  // ---------- Output pane (Quiet Paper) ----------
  const outLang = h('b');
  const foPill = h('span', { class: 'fo-pill' }, h('i'), '已切备用通道');
  const md = h('div', { class: 'md qt-md', attrs: { 'aria-live': 'polite' } });
  const skel = h('div', { class: 'skel' }, h('i'), h('i'), h('i'), h('i'));
  const empty = h('div', { class: 'qt-empty' }, h('span', { text: '译文会显示在这里' }), h('span', { class: 'muted' }, kbd('Ctrl', '↵'), ' 翻译 · ', kbd('Esc'), ' 取消'));
  const errBox = h('div', { class: 'err-block' });
  const meta = h('span', { class: 'qt-meta' });
  const retryBtn = actButton('重试', 'retry', () => translate({ bypassCache: true }));
  const copyBtn = actButton('复制', 'copy', () => copyAll());
  const glossBtn = actButton('+ 存术语', null, () => {
    const sel = window.getSelection()?.toString() ?? '';
    glossary.show(glossBtn, sel.length <= 120 ? sel : '');
  });
  const outPane = h(
    'section',
    { class: 'qt-out paper-pane' },
    h('div', { class: 'qt-out-head' }, outLang, h('span', { text: '· 译文' }), h('span', { class: 'flex' }), foPill),
    h('div', { class: 'qt-out-body' }, empty, skel, md, errBox),
    h('div', { class: 'qt-out-foot' }, meta, h('span', { class: 'flex' }), glossBtn, retryBtn, copyBtn),
  );

  const el = h('section', { class: 'surface surface-quick', attrs: { 'aria-label': 'Margin 快捷双栏' } }, header, h('div', { class: 'qt-body' }, srcPane, outPane));
  root.replaceChildren(el);
  const glossary = createGlossaryPopover(el, ctx.send, (entry) => toast('ok', entry.v ? `已存术语：${entry.k} → ${entry.v}` : `已存术语：${entry.k}（保留原词）`));

  // ---------- Behaviour ----------
  function pickLang(which: 'source' | 'target'): void {
    const anchor = which === 'source' ? srcChip : tgtChip;
    if (anchor.getAttribute('aria-expanded') === 'true') {
      closeMenus();
      return;
    }
    openMenu(anchor, languageOptions(which), which === 'source' ? sourceLang : targetLang, (code) => {
      if (which === 'source') sourceLang = code;
      else targetLang = code;
      paintLangs();
    }, { minWidth: 168 });
  }

  function swapLangs(): void {
    const prevSource = sourceLang;
    sourceLang = targetLang === 'auto' ? run.resolvedTargetLang || 'en' : targetLang;
    targetLang = prevSource === 'auto' ? (sourceLang.toLowerCase().startsWith('zh') ? 'en' : 'zh-CN') : prevSource;
    swapped = !swapped;
    swapBtn.classList.toggle('flip', swapped);
    // Move a finished translation back into the editor for round-tripping.
    if (run.status === 'done' && run.text.trim()) {
      input.value = run.text;
      resetOutput();
      updateCount();
    }
    renderOut();
  }

  function paintLangs(): void {
    setText(srcLabel, langLabel(sourceLang));
    setText(tgtLabel, targetLangLabel(targetLang));
    const output = targetLang === 'auto' ? run.resolvedTargetLang : targetLang;
    setText(outLang, output ? langLabel(output) : '智能双语');
  }

  function updateCount(): void {
    const n = input.value.length;
    setText(count, n.toLocaleString('en-US'));
    counter.classList.toggle('over', n > SOFT_LIMIT);
    updateGoButton();
  }

  function isBusy(): boolean {
    return run.status === 'pending' || run.status === 'streaming';
  }

  function updateGoButton(): void {
    const busy = isBusy();
    goBtn.disabled = !busy && !input.value.trim() && !attachment?.token;
    // Keep the same arc mounted across streaming deltas so its motion stays continuous.
    if (goBtn.classList.contains('busy') === busy) return;
    goBtn.classList.toggle('busy', busy);
    goIconWrap.replaceChildren(busy ? h('i', { class: 'att-spin on-solid' }) : icon('translate', 'ic sm'));
    setText(goLabel, busy ? '翻译中…' : '翻译');
    setText(goHint, busy ? 'Esc' : 'Ctrl ↵');
    goBtn.title = busy ? '点击或按 Esc 取消翻译' : '翻译 · Ctrl+Enter';
  }

  function resetOutput(): void {
    run.runId = null;
    run.resolvedTargetLang = null;
    run.status = 'idle';
    run.text = '';
    run.providerLabel = '';
    run.error = null;
    run.failoverFrom = null;
    run.fallbackNote = null;
    run.elapsedMs = null;
    run.cached = false;
    run.lastRequest = null;
  }

  function beginRun(runId: string, text: string, useVision: boolean): void {
    resetOutput();
    run.runId = runId;
    run.status = 'pending';
    run.resolvedTargetLang = targetLang === 'auto' ? inferAutoTargetLang(text) : null;
    run.lastRequest = { text, useVision };
  }

  function translate(opts: { bypassCache?: boolean; useVision?: boolean } = {}): void {
    const text = input.value;
    const useVision = !!opts.useVision;
    if (!text.trim() && !(useVision && attachment?.token)) {
      input.focus();
      return;
    }
    if (isBusy() && run.runId) ctx.send({ type: 'cancelRun', runId: run.runId });
    const runId = newRunId();
    beginRun(runId, text, useVision);
    ctx.send({
      type: 'runTranslate',
      runId,
      scene: useVision ? 'vision' : 'quick-window',
      action: 'translate',
      text,
      sourceLang,
      targetLang,
      imageToken: attachment?.token ?? null,
      useVision,
      bypassCache: !!opts.bypassCache,
    });
    renderOut();
  }

  function onVision(): void {
    if (attachment?.token && canVision) translate({ useVision: true });
    else ctx.send({ type: 'triggerRegionCapture' });
  }

  function finishCancellation(): void {
    run.runId = null;
    run.status = run.text ? 'done' : 'idle';
    if (!run.text) run.resolvedTargetLang = null;
  }

  function cancel(): boolean {
    if (isBusy() && run.runId) {
      ctx.send({ type: 'cancelRun', runId: run.runId });
      finishCancellation();
      renderOut();
      return true;
    }
    return false;
  }

  function closeWindow(): void {
    cancel();
    ctx.send({ type: 'closeSurface', surface: ctx.surface });
  }

  function clearAll(): void {
    input.value = '';
    if (attachment) removeAttachment();
    cancel();
    resetOutput();
    updateCount();
    renderOut();
    input.focus();
  }

  function copyAll(): void {
    const text = run.text.trim();
    if (!text) return;
    ctx.send({ type: 'copyText', text });
    if (!ctx.hosted) void navigator.clipboard?.writeText(text).catch(() => undefined);
    flashButton(copyBtn, '已复制');
  }

  function removeAttachment(): void {
    pasteSeq += 1; // invalidates any in-flight FileReader so it can never resurrect the image
    if (attachment?.previewUrl?.startsWith('blob:')) URL.revokeObjectURL(attachment.previewUrl);
    attachment = null;
    ctx.send({ type: 'clearImageAttachment', surface: ctx.surface });
    renderAttachment();
    updateCount();
  }

  async function acceptImage(file: Blob): Promise<void> {
    if (file.size > MAX_IMAGE_BYTES) {
      toast('warn', '图片超过 12 MB，请缩小后再粘贴');
      return;
    }
    pasteSeq += 1;
    const seq = pasteSeq;
    if (attachment?.previewUrl?.startsWith('blob:')) URL.revokeObjectURL(attachment.previewUrl);
    let previewUrl: string | null = null;
    try {
      previewUrl = typeof URL.createObjectURL === 'function' ? URL.createObjectURL(file) : null;
    } catch {
      previewUrl = null;
    }
    attachment = { previewUrl, token: null, width: null, height: null, badge: null, bytes: file.size, state: 'uploading' };
    renderAttachment();
    let dataBase64: string;
    try {
      dataBase64 = await blobToBase64(file, () => seq === pasteSeq);
    } catch {
      if (seq === pasteSeq) {
        attachment = null;
        renderAttachment();
        toast('error', '读取剪贴板图片失败');
      }
      return;
    }
    if (seq !== pasteSeq) return; // removed or superseded while reading
    ctx.send({ type: 'pasteImageBase64', surface: ctx.surface, dataBase64 });
  }

  function renderAttachment(): void {
    attach.classList.toggle('gone', !attachment);
    if (!attachment) {
      thumbSrc(null);
      return;
    }
    thumbSrc(attachment.previewUrl);
    const bits: string[] = [];
    if (attachment.width && attachment.height) bits.push(`${attachment.width}×${attachment.height}`);
    if (attachment.bytes) bits.push(`${Math.max(1, Math.round(attachment.bytes / 1024))} KB`);
    setText(attMeta, bits.join(' · '));
    attState.replaceChildren();
    attState.className = `att-state ${attachment.state}`;
    if (attachment.state === 'uploading') attState.append(h('i', { class: 'att-spin' }), '识别中…');
    else attState.append(icon('check', 'ic sm'), attachment.badge ? `已识别 · ${attachment.badge}` : '已附加');
  }

  function thumbSrc(url: string | null): void {
    const safe = safeImageSrc(url);
    if (safe) {
      if (attThumb.getAttribute('src') !== safe) attThumb.src = safe;
    } else attThumb.removeAttribute('src');
  }

  function renderOut(): void {
    streamFrame.cancel();
    paintLangs();
    const waiting = run.status === 'pending' || (run.status === 'streaming' && !run.text);
    show(empty, run.status === 'idle');
    show(skel, waiting);
    show(errBox, run.status === 'error');
    const showMd = !waiting && (run.status === 'streaming' || run.status === 'done');
    show(md, showMd);
    if (showMd) {
      renderMarkdownInto(md, run.text);
      if (run.status === 'streaming') (md.lastElementChild ?? md).appendChild(h('span', { class: 'caret', attrs: { 'aria-hidden': 'true' } }));
    }
    if (run.status === 'error' && run.error) {
      errBox.replaceChildren(
        icon('alert', 'ic'),
        h('div', null, h('div', { class: 'err-title', text: '翻译失败' }), h('div', { text: run.error.message }), h('div', { class: 'err-code', text: run.error.code })),
      );
    }
    show(foPill, !!run.failoverFrom);
    foPill.title = run.failoverFrom ? `主通道 ${run.failoverFrom} 不可用，已自动兜底` : '';
    const parts: string[] = [];
    if (run.providerLabel) parts.push(run.providerLabel);
    if (run.status === 'done' && run.elapsedMs !== null) parts.push(run.cached ? '缓存' : fmtMs(run.elapsedMs));
    setText(meta, parts.join(' · '));
    meta.title = run.fallbackNote ?? '';
    updateGoButton();
    copyBtn.disabled = !run.text.trim();
    retryBtn.disabled = isBusy() || !run.lastRequest;
    glossBtn.disabled = run.status === 'idle';
    visionBtn.title = attachment?.token && canVision ? '用视觉模型精翻附加的图片' : '框选屏幕区域识别并翻译';
  }

  function applySnapshot(m: QuickInitSnapshotMsg): void {
    if (typeof m.text === 'string' && (m.text || !input.value)) input.value = m.text;
    if (m.targetLang) targetLang = m.targetLang;
    canVision = !!m.canVision;
    if (m.imageToken || m.imageDataUrl) {
      pasteSeq += 1;
      const keepLocal = attachment?.previewUrl && !m.imageDataUrl ? attachment.previewUrl : null;
      attachment = {
        previewUrl: m.imageDataUrl ?? keepLocal,
        token: m.imageToken ?? null,
        width: m.imageWidth ?? null,
        height: m.imageHeight ?? null,
        badge: m.ocrBadge ?? null,
        bytes: attachment?.bytes ?? null,
        state: 'ready',
      };
    } else if (attachment && attachment.state === 'uploading') {
      pasteSeq += 1;
      attachment = null;
    }
    renderAttachment();
    updateCount();
    renderOut();
    if (m.autoTrigger && (input.value.trim() || attachment?.token)) translate();
    else if (!glossary.open) input.focus();
  }

  // ---------- Events ----------
  input.addEventListener('input', updateCount);
  input.addEventListener('keydown', (e) => {
    if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
      e.preventDefault();
      translate();
    }
  });
  input.addEventListener('paste', (e) => {
    const items = e.clipboardData?.items;
    if (!items) return;
    for (const item of Array.from(items)) {
      if (item.kind === 'file' && item.type.startsWith('image/')) {
        const file = item.getAsFile();
        if (!file) continue;
        e.preventDefault();
        void acceptImage(file);
        return;
      }
    }
  });

  const onKey = (e: KeyboardEvent): void => {
    if (e.key !== 'Escape' || isMenuOpen()) return;
    if (glossary.close()) {
      e.preventDefault();
      return;
    }
    if (cancel()) {
      e.preventDefault();
      return;
    }
    if (!pinned) {
      e.preventDefault();
      closeWindow();
    }
  };
  document.addEventListener('keydown', onKey);

  renderAttachment();
  updateCount();
  renderOut();
  const initialFocus = requestAnimationFrame(() => {
    if (!el.contains(document.activeElement)) input.focus();
  });

  return {
    el,
    handle(msg: HostToWebMessage) {
      switch (msg.type) {
        case 'quickInitSnapshot':
          applySnapshot(msg);
          break;
        case 'resultRunStarted':
          // Host-initiated run (e.g. region capture routed into QuickTranslate).
          if (msg.runId !== run.runId) {
            if (msg.sourceText) input.value = msg.sourceText;
            if (msg.targetLang) targetLang = msg.targetLang;
            canVision = !!msg.canVision;
            beginRun(msg.runId, msg.sourceText, msg.scene === 'vision');
            updateCount();
            renderOut();
          }
          break;
        case 'resultRunDelta':
          if (msg.runId !== run.runId || run.status === 'done' || run.status === 'error') return;
          run.status = 'streaming';
          run.text = msg.accumulatedText ?? '';
          run.providerLabel = msg.providerLabel ?? run.providerLabel;
          run.failoverFrom = msg.failoverFrom ?? run.failoverFrom;
          streamFrame.schedule();
          break;
        case 'resultRunCompleted':
          if (msg.runId !== run.runId) return;
          run.status = 'done';
          if (msg.resolvedTargetLang && msg.resolvedTargetLang !== 'auto') run.resolvedTargetLang = msg.resolvedTargetLang;
          run.text = msg.translatedText ?? '';
          run.providerLabel = msg.providerLabel ?? run.providerLabel;
          run.failoverFrom = msg.failoverFrom ?? null;
          run.fallbackNote = msg.fallbackNote ?? null;
          run.elapsedMs = msg.elapsedMs;
          run.cached = !!msg.cached;
          renderOut();
          break;
        case 'resultRunFailed':
          if (msg.runId !== run.runId) return;
          if (msg.code === 'cancelled') finishCancellation();
          else run.status = 'error';
          run.error = { code: msg.code, message: msg.message, retryable: msg.retryable };
          canVision = !!msg.canVision;
          renderOut();
          break;
        case 'toast':
          toast(msg.level, msg.message);
          break;
        default:
          break;
      }
    },
    destroy() {
      cancelAnimationFrame(initialFocus);
      streamFrame.cancel();
      document.removeEventListener('keydown', onKey);
      glossary.close();
      closeMenus();
      if (attachment?.previewUrl?.startsWith('blob:')) URL.revokeObjectURL(attachment.previewUrl);
    },
  };
}
