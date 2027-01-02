import { afterEach, describe, expect, it } from 'vitest';
import type { SurfaceController } from '../src/shared/contract';
import { mountResultCard } from '../src/surfaces/result';
import { byText, click, flush, harness, key, started } from './helpers';

let ctl: SurfaceController | null = null;
afterEach(() => {
  ctl?.destroy();
  ctl = null;
});

function setup() {
  const t = harness('result-card');
  ctl = mountResultCard(t.root, t.ctx);
  return { ...t, ctl };
}

describe('ResultCard', () => {
  it('shows the resolved target without changing the auto choice for retries', () => {
    const t = setup();
    const button = t.root.querySelector('.lang-btn')!;
    t.ctl.handle(started({ targetLang: 'auto' }));
    expect(button.textContent).toBe('译为 自动 (中⇄英)');
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', resolvedTargetLang: 'zh-CN', translatedText: '你好', providerLabel: 'p', elapsedMs: 20, cached: false, failoverFrom: null, fallbackNote: null });
    expect(button.textContent).toBe('译为 简体中文');
    click(button);
    const first = document.querySelector('.menu-item')!;
    expect(first.getAttribute('aria-selected')).toBe('true');
    expect(first.querySelector('.menu-label')?.textContent).toBe('自动 (中⇄英)');
    click(first);
    expect(t.last('runTranslate')?.targetLang).toBe('auto');
    expect(button.textContent).toBe('译为 自动 (中⇄英)');
    t.ctl.handle({ type: 'resultRunCompleted', runId: t.last('runTranslate')!.runId, resolvedTargetLang: null, translatedText: '你好', providerLabel: 'p', elapsedMs: 20, cached: false, failoverFrom: null, fallbackNote: null });
    expect(button.textContent).toBe('译为 自动 (中⇄英)');
  });

  it('streams then finalises markdown into the Quiet Paper body', async () => {
    const t = setup();
    t.ctl.handle(started());
    expect(t.root.querySelector<HTMLElement>('.skel')!.hidden).toBe(false);
    t.ctl.handle({ type: 'resultRunDelta', runId: 'r1', accumulatedText: '**KV Cache** 量化', providerLabel: 'OpenAI Gateway · gemini-3.5-flash-lite', failoverFrom: null });
    await new Promise(requestAnimationFrame);
    const md = t.root.querySelector<HTMLElement>('.rc-md')!;
    expect(md.querySelector('strong')?.textContent).toBe('KV Cache');
    expect(md.querySelector('.caret')).not.toBeNull();
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: '**KV Cache** 量化\n\n- `Transformer`', providerLabel: 'OpenAI Gateway · gemini-3.5-flash-lite', elapsedMs: 1184, cached: false, failoverFrom: null, fallbackNote: null });
    expect(md.querySelector('.caret')).toBeNull();
    expect(md.querySelector('li code')?.textContent).toBe('Transformer');
    expect(t.root.querySelector('.rc-meta')?.textContent).toBe('OpenAI Gateway · gemini-3.5-flash-lite · 1.2s');
    expect(t.root.querySelector('.mtag')?.textContent).toBe('PP-OCRv6 · 24ms');
  });

  it('renders hostile model output inertly', () => {
    const t = setup();
    t.ctl.handle(started());
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: '<img src=x onerror=alert(1)><script>alert(2)</script>', providerLabel: '<b>p</b>', elapsedMs: 5, cached: false, failoverFrom: null, fallbackNote: null });
    expect(t.root.querySelector('.rc-md img')).toBeNull();
    expect(t.root.querySelector('script')).toBeNull();
    expect(t.root.querySelector('.rc-meta b')).toBeNull();
    expect(t.root.querySelector('.rc-md')?.textContent).toContain('<img src=x onerror=alert(1)>');
  });

  it('ignores deltas from a stale run', () => {
    const t = setup();
    t.ctl.handle(started({ runId: 'r2' }));
    t.ctl.handle({ type: 'resultRunDelta', runId: 'old', accumulatedText: 'STALE', providerLabel: 'x', failoverFrom: null });
    expect(t.root.querySelector('.rc-md')?.textContent).not.toContain('STALE');
  });

  it('Esc closes when unpinned, but not when pinned', () => {
    const t = setup();
    t.ctl.handle(started());
    key('Escape');
    expect(t.last('closeSurface')).toEqual({ type: 'closeSurface', surface: 'result-card' });
    expect(t.last('cancelRun')).toEqual({ type: 'cancelRun', runId: 'r1' });

    t.sent.length = 0;
    click(t.root.querySelector('button[title^="固定"]'));
    expect(t.last('togglePin')).toEqual({ type: 'togglePin', surface: 'result-card', pinned: true });
    key('Escape');
    expect(t.last('closeSurface')).toBeUndefined();
  });

  it('Ctrl+C with no selection copies the full translation', () => {
    const t = setup();
    t.ctl.handle(started());
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: '完整译文 **全文**', providerLabel: 'p', elapsedMs: 900, cached: true, failoverFrom: null, fallbackNote: null });
    window.getSelection()?.removeAllRanges();
    const ev = key('c', { ctrlKey: true });
    expect(ev.defaultPrevented).toBe(true);
    expect(t.last('copyText')).toEqual({ type: 'copyText', text: '完整译文 **全文**' });
    expect(byText(t.root, '.act', '已复制')).toBeTruthy();
    expect(t.root.querySelector('.rc-meta')?.textContent).toContain('缓存');
  });

  it('Ctrl+C with an active selection defers to native copy', () => {
    const t = setup();
    t.ctl.handle(started());
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: '选中 部分', providerLabel: 'p', elapsedMs: 900, cached: false, failoverFrom: null, fallbackNote: null });
    const md = t.root.querySelector('.rc-md')!;
    const range = document.createRange();
    range.selectNodeContents(md);
    window.getSelection()!.removeAllRanges();
    window.getSelection()!.addRange(range);
    const ev = key('c', { ctrlKey: true });
    expect(ev.defaultPrevented).toBe(false);
    expect(t.last('copyText')).toBeUndefined();
    window.getSelection()!.removeAllRanges();
  });

  it('shows the failover pill only when failoverFrom is present', async () => {
    const t = setup();
    t.ctl.handle(started());
    const pill = t.root.querySelector<HTMLElement>('.fo-pill')!;
    expect(pill.hidden).toBe(true);
    t.ctl.handle({ type: 'resultRunDelta', runId: 'r1', accumulatedText: '部分', providerLabel: 'DeepSeek · deepseek-chat', failoverFrom: 'relay.example.invalid' });
    await new Promise(requestAnimationFrame);
    expect(pill.hidden).toBe(false);
    expect(pill.textContent).toContain('已切备用通道');
    expect(pill.title).toContain('relay.example.invalid');
  });

  it('shows 视觉精翻 only when canVision && imageToken, and runs a vision request', () => {
    const t = setup();
    const vision = () => byText<HTMLButtonElement>(t.root, '.act', '视觉精翻')!;
    t.ctl.handle(started({ canVision: false }));
    expect(vision().hidden).toBe(true);
    t.ctl.handle(started({ runId: 'r3', canVision: true, imageToken: null }));
    expect(vision().hidden).toBe(true);
    t.ctl.handle(started({ runId: 'r4', canVision: true, imageToken: 'img-9' }));
    expect(vision().hidden).toBe(false);
    click(vision());
    const run = t.last('runTranslate')!;
    expect(run).toMatchObject({ scene: 'vision', useVision: true, imageToken: 'img-9', targetLang: 'zh-CN' });
  });

  it('重试 re-runs with bypassCache: true', () => {
    const t = setup();
    t.ctl.handle(started({ scene: 'selection', imageToken: null }));
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: 'x', providerLabel: 'p', elapsedMs: 1, cached: true, failoverFrom: null, fallbackNote: null });
    click(byText(t.root, '.act', '重试'));
    expect(t.last('runTranslate')).toMatchObject({ scene: 'selection', bypassCache: true, useVision: false, imageToken: null, sourceLang: 'auto' });
  });

  it('+ 存术语 saves an entry where empty 译法 means keep-original', async () => {
    const t = setup();
    t.ctl.handle(started());
    t.ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: 'x', providerLabel: 'p', elapsedMs: 1, cached: false, failoverFrom: null, fallbackNote: null });
    click(byText(t.root, '.act', '存术语'));
    await flush();
    const form = t.root.querySelector<HTMLFormElement>('.glossary-pop form')!;
    const inputs = form.querySelectorAll<HTMLInputElement>('input');
    inputs[0]!.value = 'KV Cache';
    inputs[0]!.dispatchEvent(new Event('input'));
    inputs[2]!.value = 'AI';
    form.requestSubmit();
    expect(t.last('saveGlossaryTerm')).toEqual({ type: 'saveGlossaryTerm', entry: { k: 'KV Cache', v: '', domain: 'AI', caseSensitive: false, enabled: true } });
    expect(t.root.querySelector('.glossary-pop')).toBeNull();
  });

  it('keeps focus in the modal glossary and restores the opener on Escape or cancel', () => {
    const t = setup();
    t.ctl.handle(started());
    const opener = byText<HTMLButtonElement>(t.root, '.act', '存术语')!;
    click(opener);
    const dialog = t.root.querySelector('div[role="dialog"][aria-modal="true"]')!;
    expect(dialog.querySelector('form')?.hasAttribute('role')).toBe(false);
    const first = dialog.querySelector('input')!;
    const cancel = byText(dialog, 'button', '取消')!;
    expect(document.activeElement).toBe(first);
    key('Tab', { shiftKey: true }, first);
    expect(document.activeElement).toBe(cancel);
    key('Tab', {}, cancel);
    expect(document.activeElement).toBe(first);
    key('Escape', {}, first);
    expect(dialog.isConnected).toBe(false);
    expect(document.activeElement).toBe(opener);
    expect(t.sent).toEqual([]);
    click(opener);
    click(byText(t.root, 'button', '取消'));
    expect(document.activeElement).toBe(opener);
  });

  it('starts native card resizing only on a primary grip press', () => {
    const t = setup();
    const grip = t.root.querySelector('[aria-label="调整卡片大小"]')!;
    grip.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 2 }));
    expect(t.last('startResizeSurface')).toBeUndefined();
    grip.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 0 }));
    expect(t.last('startResizeSurface')).toEqual({ type: 'startResizeSurface', surface: 'result-card' });
    expect(t.last('startDragSurface')).toBeUndefined();
  });

  it('header drag starts a native surface drag, buttons do not', () => {
    const t = setup();
    const head = t.root.querySelector('.rc-head')!;
    head.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 0 }));
    expect(t.last('startDragSurface')).toEqual({ type: 'startDragSurface', surface: 'result-card' });
    t.sent.length = 0;
    t.root.querySelector('.rc-head button')!.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, button: 0 }));
    expect(t.last('startDragSurface')).toBeUndefined();
  });

  it('renders a readable error with the failure code', () => {
    const t = setup();
    t.ctl.handle(started());
    t.ctl.handle({ type: 'resultRunFailed', runId: 'r1', code: 'rate-limited', message: '429 Too Many Requests', canVision: false, retryable: true });
    const err = t.root.querySelector<HTMLElement>('.err-block')!;
    expect(err.hidden).toBe(false);
    expect(err.textContent).toContain('请求过于频繁');
    expect(err.textContent).toContain('429 Too Many Requests');
  });
});
