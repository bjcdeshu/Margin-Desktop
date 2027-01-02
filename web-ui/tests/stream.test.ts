import { afterEach, describe, expect, it, vi } from 'vitest';
import type { SurfaceController } from '../src/shared/contract';
import * as dom from '../src/shared/dom';
import { mountQuickTranslate } from '../src/surfaces/quick';
import { mountResultCard } from '../src/surfaces/result';
import { harness, key, started } from './helpers';

let controller: SurfaceController | undefined;
afterEach(() => {
  controller?.destroy();
  controller = undefined;
});

describe.each(['result-card', 'quick-translate'] as const)('%s stream frames', (surface) => {
  function setup() {
    const { root, ctx } = harness(surface);
    const mount = surface === 'result-card' ? mountResultCard : mountQuickTranslate;
    const ctl = controller = mount(root, ctx);
    const frames = new Map<number, FrameRequestCallback>();
    let id = 100;
    vi.spyOn(window, 'requestAnimationFrame').mockImplementation((fn) => {
      frames.set(++id, fn);
      return id;
    });
    vi.spyOn(window, 'cancelAnimationFrame').mockImplementation((handle) => { frames.delete(handle); });
    const paint = () => {
      const queued = [...frames.values()];
      frames.clear();
      queued.forEach((fn) => fn(0));
    };
    const delta = (accumulatedText: string) => ctl.handle({
      type: 'resultRunDelta', runId: 'r1', accumulatedText, providerLabel: 'p', failoverFrom: null,
    });
    const imageCheck = vi.spyOn(dom, 'safeImageSrc');
    ctl.handle(started({ imageDataUrl: 'data:image/png;base64,AAAA' }));
    return { ctl, root, frames, paint, delta, imageCheck };
  }

  it('paints only the latest delta once per frame and flushes completion immediately', () => {
    const { ctl, root, frames, paint, delta, imageCheck } = setup();
    const md = root.querySelector('.md')!;
    const icon = root.querySelector('.rc-title-ic svg');
    const replace = vi.spyOn(md, 'replaceChildren');
    delta('a');
    delta('ab');
    delta('**abc**');
    expect(frames.size).toBe(1);
    expect(replace).not.toHaveBeenCalled();
    paint();
    expect(replace).toHaveBeenCalledTimes(1);
    expect(md.querySelector('strong')?.textContent).toBe('abc');
    delta('pending');
    ctl.handle({ type: 'resultRunCompleted', runId: 'r1', translatedText: 'final', providerLabel: 'p', elapsedMs: 1, cached: false, failoverFrom: null, fallbackNote: null });
    expect(frames.size).toBe(0);
    expect(md.textContent).toBe('final');
    expect(md.querySelector('.caret')).toBeNull();
    if (surface === 'result-card') {
      expect(icon).not.toBeNull();
      expect(root.querySelector('.rc-title-ic svg')).toBe(icon);
      expect(imageCheck).toHaveBeenCalledTimes(1);
    }
  });

  it.each(['error', 'cancel', 'restart', 'destroy'])('discards the pending frame on %s', (end) => {
    const { ctl, root, frames, delta } = setup();
    delta('pending');
    expect(frames.size).toBe(1);
    if (end === 'error') {
      ctl.handle({ type: 'resultRunFailed', runId: 'r1', code: 'timeout', message: 'timeout', canVision: false, retryable: true });
      expect(root.querySelector('.err-block')?.textContent).toContain('timeout');
    } else if (end === 'cancel') key('Escape');
    else if (end === 'restart') ctl.handle(started({ runId: 'new' }));
    else {
      ctl.destroy();
      controller = undefined;
    }
    expect(frames.size).toBe(0);
  });
});
