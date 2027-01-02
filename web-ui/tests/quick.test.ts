import { afterEach, describe, expect, it } from 'vitest';
import type { SurfaceController } from '../src/shared/contract';
import { blobToBase64, mountQuickTranslate } from '../src/surfaces/quick';
import { byText, click, harness, key, started } from './helpers';

let ctl: SurfaceController | null = null;
afterEach(() => {
  ctl?.destroy();
  ctl = null;
});

function setup() {
  const t = harness('quick-translate');
  ctl = mountQuickTranslate(t.root, t.ctx);
  const input = t.root.querySelector<HTMLTextAreaElement>('.qt-input')!;
  const type = (v: string) => {
    input.value = v;
    input.dispatchEvent(new Event('input'));
  };
  return { ...t, ctl, input, type };
}

describe('QuickTranslate', () => {
  it.each(['pending', 'streaming'])('replaces the glyph with a stable arc and cancels on click while %s', (phase) => {
    const t = setup();
    const go = t.root.querySelector<HTMLButtonElement>('.qt-src-foot .btn-primary')!;
    t.type('Hello');
    expect(go.querySelector('svg.ic.sm')).not.toBeNull();
    expect(go.textContent).toBe('翻译Ctrl ↵');
    click(go);
    const runId = t.last('runTranslate')!.runId;
    const arc = go.querySelector('i.att-spin.on-solid');
    expect(arc).not.toBeNull();
    if (phase === 'streaming') {
      t.ctl.handle({ type: 'resultRunDelta', runId, accumulatedText: '你', providerLabel: 'p', failoverFrom: null });
      expect(go.querySelector('.att-spin')).toBe(arc);
    }
    expect(go.querySelector('.ic')).toBeNull();
    expect(go.textContent).toBe('翻译中…Esc');
    expect(go.title).toBe('点击或按 Esc 取消翻译');
    t.type('');
    expect(go.disabled).toBe(false);
    click(go);
    expect(t.all('cancelRun')).toEqual([{ type: 'cancelRun', runId }]);
    expect(t.all('runTranslate')).toHaveLength(1);
    expect(go.disabled).toBe(true);
    expect(go.querySelector('.att-spin')).toBeNull();
    expect(go.querySelector('svg.ic.sm')).not.toBeNull();
    expect(go.textContent).toBe('翻译Ctrl ↵');
    expect(t.root.querySelector('.qt-md')?.textContent).toBe(phase === 'streaming' ? '你' : '');
  });

  it('restores the translate action after failure and success', () => {
    const t = setup();
    const go = t.root.querySelector<HTMLButtonElement>('.qt-src-foot .btn-primary')!;
    t.type('Hello');
    click(go);
    t.ctl.handle({ type: 'resultRunFailed', runId: t.last('runTranslate')!.runId, code: 'timeout', message: '超时', canVision: false, retryable: true });
    expect(go.textContent).toBe('翻译Ctrl ↵');
    click(go);
    expect(t.all('runTranslate')).toHaveLength(2);
    t.ctl.handle({ type: 'resultRunCompleted', runId: t.last('runTranslate')!.runId, translatedText: '你好', providerLabel: 'p', elapsedMs: 300, cached: false, failoverFrom: null, fallbackNote: null });
    expect(go.textContent).toBe('翻译Ctrl ↵');
    expect(go.title).toBe('翻译 · Ctrl+Enter');
    expect(go.querySelector('.att-spin')).toBeNull();
  });

  it('keeps auto selected while the output changes from idle to inferred to host-resolved', () => {
    const t = setup();
    const chips = t.root.querySelectorAll('.lang-chip');
    const output = t.root.querySelector('.qt-out-head b')!;
    click(chips[1]);
    const first = document.querySelector('.menu-item')!;
    expect(first.querySelector('.menu-label')?.textContent).toBe('自动 (中⇄英)');
    click(first);
    expect(chips[0].textContent).toBe('自动检测');
    expect(chips[1].textContent).toBe('自动 (中⇄英)');
    expect(output.textContent).toBe('智能双语');

    t.type('你好');
    key('Enter', { ctrlKey: true }, t.input);
    const { runId, targetLang } = t.last('runTranslate')!;
    expect(targetLang).toBe('auto');
    expect(output.textContent).toBe('英文');
    t.ctl.handle({ type: 'resultRunDelta', runId, accumulatedText: '你', providerLabel: 'p', failoverFrom: null });
    expect(output.textContent).toBe('英文');
    t.ctl.handle({ type: 'resultRunCompleted', runId, resolvedTargetLang: 'zh-CN', translatedText: '你好', providerLabel: 'p', elapsedMs: 20, cached: true, failoverFrom: null, fallbackNote: null });
    expect(output.textContent).toBe('简体中文');
    expect(chips[1].textContent).toBe('自动 (中⇄英)');
    click(t.root.querySelector('.swap-btn'));
    expect(chips[0].textContent).toBe('简体中文');
    expect(chips[1].textContent).toBe('英文');
  });

  it('recomputes auto for each request, tolerates legacy completion and resets on clear', () => {
    const t = setup();
    const output = t.root.querySelector('.qt-out-head b')!;
    t.ctl.handle({ type: 'quickInitSnapshot', text: 'Hello', targetLang: 'auto', imageToken: null, imageDataUrl: null, imageWidth: null, imageHeight: null, ocrBadge: null, autoTrigger: true, canVision: false });
    expect(output.textContent).toBe('简体中文');
    const runId = t.last('runTranslate')!.runId;
    t.ctl.handle({ type: 'resultRunCompleted', runId, translatedText: '你好', providerLabel: 'p', elapsedMs: 50, cached: false, failoverFrom: null, fallbackNote: null });
    expect(output.textContent).toBe('简体中文');
    t.type('再见');
    click(t.root.querySelector('.btn-primary'));
    expect(output.textContent).toBe('英文');
    click(byText(t.root, '.ghost-btn', '清空'));
    expect(output.textContent).toBe('智能双语');
    click(t.root.querySelector('.swap-btn'));
    expect(t.root.querySelector('.lang-chip')?.textContent).toBe('英文');
  });

  it('previews auto for host-initiated runs and restores the idle header on cancellation', () => {
    const t = setup();
    t.ctl.handle(started({ targetLang: 'auto', sourceText: '测试' }));
    const output = t.root.querySelector('.qt-out-head b')!;
    expect(output.textContent).toBe('英文');
    key('Escape');
    expect(output.textContent).toBe('智能双语');
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', resolvedTargetLang: 'en', translatedText: 'Test', providerLabel: 'p', elapsedMs: 20, cached: false, failoverFrom: null, fallbackNote: null });
    expect(output.textContent).toBe('智能双语');
  });

  it('keeps explicit target labels independent of the automatic preview', () => {
    const t = setup();
    t.ctl.handle(started({ targetLang: 'ja', sourceText: '测试' }));
    const output = t.root.querySelector('.qt-out-head b')!;
    expect(output.textContent).toBe('日文');
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: 'テスト', providerLabel: 'p', elapsedMs: 20, cached: false, failoverFrom: null, fallbackNote: null });
    expect(output.textContent).toBe('日文');
  });

  it('Ctrl+Enter sends a quick-window runTranslate', () => {
    const t = setup();
    t.type('Hello world');
    key('Enter', { ctrlKey: true }, t.input);
    expect(t.last('runTranslate')).toMatchObject({
      type: 'runTranslate',
      scene: 'quick-window',
      action: 'translate',
      text: 'Hello world',
      sourceLang: 'auto',
      targetLang: 'zh-CN',
      useVision: false,
      bypassCache: false,
    });
    expect(t.root.querySelector<HTMLElement>('.qt-out .skel')!.hidden).toBe(false);
  });

  it('plain Enter does not translate', () => {
    const t = setup();
    t.type('Hello');
    key('Enter', {}, t.input);
    expect(t.last('runTranslate')).toBeUndefined();
  });

  it('live character counter uses the real length', () => {
    const t = setup();
    t.type('x'.repeat(1234));
    expect(t.root.querySelector('.count b')?.textContent).toBe('1,234');
    t.type('x'.repeat(5001));
    expect(t.root.querySelector('.count')?.classList.contains('over')).toBe(true);
  });

  it('swap flips languages (auto → target) and spins the button', () => {
    const t = setup();
    const swap = t.root.querySelector<HTMLButtonElement>('.swap-btn')!;
    click(swap);
    expect(swap.classList.contains('flip')).toBe(true);
    const chips = t.root.querySelectorAll('.lang-chip');
    expect(chips[0]?.textContent).toContain('简体中文');
    expect(chips[1]?.textContent).toContain('英文');
    t.type('你好');
    key('Enter', { ctrlKey: true }, t.input);
    expect(t.last('runTranslate')).toMatchObject({ sourceLang: 'zh-CN', targetLang: 'en' });
  });

  it('swap after a finished run moves the translation into the editor', () => {
    const t = setup();
    t.type('Hello');
    click(t.root.querySelector('.btn-primary'));
    const runId = t.last('runTranslate')!.runId;
    t.ctl.handle({ type: 'resultRunCompleted', runId, translatedText: '你好', providerLabel: 'p', elapsedMs: 300, cached: false, failoverFrom: null, fallbackNote: null });
    click(t.root.querySelector('.swap-btn'));
    expect(t.input.value).toBe('你好');
  });

  it('streams into the paper pane and shows the failover badge', async () => {
    const t = setup();
    t.type('Hello');
    key('Enter', { ctrlKey: true }, t.input);
    const runId = t.last('runTranslate')!.runId;
    t.ctl.handle({ type: 'resultRunDelta', runId, accumulatedText: '**你好**', providerLabel: 'DeepSeek', failoverFrom: 'relay.example.invalid' });
    await new Promise(requestAnimationFrame);
    expect(t.root.querySelector('.qt-md strong')?.textContent).toBe('你好');
    expect(t.root.querySelector<HTMLElement>('.qt-out .fo-pill')!.hidden).toBe(false);
    t.ctl.handle({ type: 'resultRunCompleted', runId, translatedText: '你好', providerLabel: 'DeepSeek', elapsedMs: 2100, cached: false, failoverFrom: 'relay.example.invalid', fallbackNote: null });
    expect(t.root.querySelector('.qt-meta')?.textContent).toBe('DeepSeek · 2.1s');
    click(byText(t.root, '.qt-out .act', '复制'));
    expect(t.last('copyText')).toEqual({ type: 'copyText', text: '你好' });
  });

  it('initial focus and host snapshots do not steal glossary focus', async () => {
    const t = setup();
    t.ctl.handle(started());
    const opener = byText(t.root, '.qt-out .act', '存术语')!;
    click(opener);
    const field = t.root.querySelector('[role="dialog"] input')!;
    t.ctl.handle({ type: 'quickInitSnapshot', text: 'Hello', targetLang: 'en', imageToken: null, imageDataUrl: null, imageWidth: null, imageHeight: null, ocrBadge: null, autoTrigger: false, canVision: false });
    expect(document.activeElement).toBe(field);
    key('Escape', {}, field);
    await new Promise(requestAnimationFrame);
    expect(document.activeElement).toBe(opener);
    expect(t.last('cancelRun')).toBeUndefined();
  });

  it('Esc cancels an in-flight run before closing', () => {
    const t = setup();
    t.type('Hello');
    key('Enter', { ctrlKey: true }, t.input);
    const runId = t.last('runTranslate')!.runId;
    key('Escape');
    expect(t.last('cancelRun')).toEqual({ type: 'cancelRun', runId });
    expect(t.last('closeSurface')).toBeUndefined();
    key('Escape');
    expect(t.last('closeSurface')).toEqual({ type: 'closeSurface', surface: 'quick-translate' });
  });

  it('QuickInitSnapshot fills the editor and auto-triggers', () => {
    const t = setup();
    t.ctl.handle({ type: 'quickInitSnapshot', text: 'From clipboard', targetLang: 'ja', imageToken: null, imageDataUrl: null, imageWidth: null, imageHeight: null, ocrBadge: null, autoTrigger: true, canVision: false });
    expect(t.input.value).toBe('From clipboard');
    expect(t.last('runTranslate')).toMatchObject({ text: 'From clipboard', targetLang: 'ja' });
  });

  it('Ctrl+V image paste is sent as base64 and shows the attachment chip', async () => {
    const t = setup();
    const bytes = new Uint8Array([137, 80, 78, 71, 13, 10, 26, 10]);
    const file = new File([bytes], 'clip.png', { type: 'image/png' });
    const ev = new Event('paste', { bubbles: true, cancelable: true });
    Object.defineProperty(ev, 'clipboardData', {
      value: { items: [{ kind: 'file', type: 'image/png', getAsFile: () => file }] },
    });
    t.input.dispatchEvent(ev);
    expect(ev.defaultPrevented).toBe(true);
    const attach = t.root.querySelector<HTMLElement>('.attach')!;
    expect(attach.classList.contains('gone')).toBe(false);
    await new Promise((r) => setTimeout(r, 20));
    const msg = t.last('pasteImageBase64')!;
    expect(msg.surface).toBe('quick-translate');
    expect(msg.dataBase64).toBe(await blobToBase64(file));
    expect(msg.dataBase64).toBe('iVBORw0KGgo=');

    t.ctl.handle({ type: 'quickInitSnapshot', text: 'OCR text', targetLang: 'zh-CN', imageToken: 'img-7', imageDataUrl: null, imageWidth: 1280, imageHeight: 720, ocrBadge: 'PP-OCRv6', autoTrigger: false, canVision: true });
    expect(attach.textContent).toContain('已识别 · PP-OCRv6');
    click(byText(t.root, '.ghost-btn', '视觉翻译'));
    expect(t.last('runTranslate')).toMatchObject({ scene: 'vision', useVision: true, imageToken: 'img-7' });

    click(attach.querySelector('button[title="移除图片"]'));
    expect(t.last('clearImageAttachment')).toEqual({ type: 'clearImageAttachment', surface: 'quick-translate' });
    expect(attach.classList.contains('gone')).toBe(true);
  });

  it('视觉翻译 without an attachment triggers a region capture', () => {
    const t = setup();
    click(byText(t.root, '.ghost-btn', '视觉翻译'));
    expect(t.last('triggerRegionCapture')).toEqual({ type: 'triggerRegionCapture' });
  });

  it('removing an image while it is still being read never resurrects it', async () => {
    const t = setup();
    const file = new File([new Uint8Array(64 * 1024)], 'big.png', { type: 'image/png' });
    const ev = new Event('paste', { bubbles: true, cancelable: true });
    Object.defineProperty(ev, 'clipboardData', { value: { items: [{ kind: 'file', type: 'image/png', getAsFile: () => file }] } });
    t.input.dispatchEvent(ev);
    const attach = t.root.querySelector<HTMLElement>('.attach')!;
    expect(attach.classList.contains('gone')).toBe(false);
    // Remove synchronously, before FileReader.onload can fire.
    click(attach.querySelector('button[title="移除图片"]'));
    expect(t.last('clearImageAttachment')).toEqual({ type: 'clearImageAttachment', surface: 'quick-translate' });
    await new Promise((r) => setTimeout(r, 40));
    expect(t.last('pasteImageBase64')).toBeUndefined();
    expect(attach.classList.contains('gone')).toBe(true);
  });

  it('a newer paste supersedes an older in-flight read', async () => {
    const t = setup();
    const paste = (bytes: number[]) => {
      const file = new File([new Uint8Array(bytes)], 'c.png', { type: 'image/png' });
      const ev = new Event('paste', { bubbles: true, cancelable: true });
      Object.defineProperty(ev, 'clipboardData', { value: { items: [{ kind: 'file', type: 'image/png', getAsFile: () => file }] } });
      t.input.dispatchEvent(ev);
    };
    paste([1, 2, 3]);
    paste([137, 80, 78, 71, 13, 10, 26, 10]);
    await new Promise((r) => setTimeout(r, 40));
    const sends = t.all('pasteImageBase64');
    expect(sends).toHaveLength(1);
    expect(sends[0]!.dataBase64).toBe('iVBORw0KGgo=');
  });

  it('text paste is left to the browser', () => {
    const t = setup();
    const ev = new Event('paste', { bubbles: true, cancelable: true });
    Object.defineProperty(ev, 'clipboardData', { value: { items: [{ kind: 'string', type: 'text/plain', getAsFile: () => null }] } });
    t.input.dispatchEvent(ev);
    expect(ev.defaultPrevented).toBe(false);
    expect(t.last('pasteImageBase64')).toBeUndefined();
  });
});
