import { afterEach } from 'vitest';

// jsdom lacks a few browser APIs the surfaces touch; provide minimal stand-ins.
if (typeof window.requestAnimationFrame !== 'function') {
  window.requestAnimationFrame = (cb: FrameRequestCallback): number => window.setTimeout(() => cb(performance.now()), 0);
  window.cancelAnimationFrame = (id: number): void => window.clearTimeout(id);
}

afterEach(() => {
  document.body.replaceChildren();
  document.documentElement.removeAttribute('data-theme');
  document.documentElement.className = '';
});
