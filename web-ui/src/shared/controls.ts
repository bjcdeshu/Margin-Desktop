import { h } from './dom';
import { icon, type IconName } from './icons';

// ---------- Switch ----------

export interface Switch {
  readonly el: HTMLButtonElement;
  set(on: boolean): void;
  value(): boolean;
}

export function createSwitch(opts: { value: boolean; ariaLabel: string; onChange: (on: boolean) => void }): Switch {
  let on = opts.value;
  const el = h('button', {
    class: 'switch',
    attrs: { type: 'button', role: 'switch', 'aria-label': opts.ariaLabel },
    on: {
      click: () => {
        on = !on;
        paint();
        opts.onChange(on);
      },
    },
  });
  const paint = (): void => {
    el.classList.toggle('on', on);
    el.setAttribute('aria-checked', String(on));
  };
  paint();
  return {
    el,
    set(v) {
      on = v;
      paint();
    },
    value: () => on,
  };
}

// ---------- Toast ----------

const TOAST_ICON: Record<string, IconName> = { ok: 'check', warn: 'alert', error: 'alert', info: 'zap' };

export function toast(level: string, message: string, ms = 2800): void {
  let stack = document.querySelector<HTMLElement>('.toast-stack');
  if (!stack) {
    stack = h('div', { class: 'toast-stack', attrs: { role: 'status', 'aria-live': 'polite' } });
    document.body.appendChild(stack);
  }
  const lvl = ['ok', 'warn', 'error', 'info'].includes(level) ? level : 'info';
  const t = h('div', { class: `toast ${lvl}` }, icon(TOAST_ICON[lvl] ?? 'zap', 'ic sm'), h('span', { text: message }));
  stack.appendChild(t);
  while (stack.children.length > 3) stack.firstElementChild?.remove();
  setTimeout(() => {
    t.classList.add('out');
    setTimeout(() => t.remove(), 220);
  }, ms);
}

// ---------- Button feedback ----------

/** Temporarily swap a button's icon + label (e.g. 复制 → 已复制 ✓). */
const flashState = new WeakMap<HTMLElement, { label: string; svg: SVGElement | null; timer: number }>();

export function flashButton(btn: HTMLElement, label: string, iconName: IconName = 'check', ms = 1400): void {
  let st = flashState.get(btn);
  if (st) {
    clearTimeout(st.timer);
  } else {
    const svg = btn.querySelector('svg');
    st = { label: btn.querySelector('span')?.textContent ?? '', svg: svg ? (svg.cloneNode(true) as SVGElement) : null, timer: 0 };
    flashState.set(btn, st);
  }
  const span = btn.querySelector('span');
  const svg = btn.querySelector('svg');
  if (span) span.textContent = label;
  if (svg) svg.replaceWith(icon(iconName, svg.getAttribute('class') ?? 'ic sm'));
  btn.classList.add('flashed');
  const saved = st;
  saved.timer = window.setTimeout(() => {
    const s = btn.querySelector('span');
    if (s) s.textContent = saved.label;
    const cur = btn.querySelector('svg');
    if (saved.svg && cur) cur.replaceWith(saved.svg);
    btn.classList.remove('flashed');
    flashState.delete(btn);
  }, ms);
}

// ---------- Small builders ----------

export function actButton(label: string, iconName: IconName | null, onClick: () => void, cls = 'act'): HTMLButtonElement {
  return h(
    'button',
    { class: cls, attrs: { type: 'button' }, on: { click: onClick } },
    iconName ? icon(iconName, 'ic sm') : null,
    h('span', { text: label }),
  );
}

export function iconButton(iconName: IconName, title: string, onClick: () => void, cls = 'icon-btn'): HTMLButtonElement {
  return h('button', { class: cls, attrs: { type: 'button', title, 'aria-label': title }, on: { click: onClick } }, icon(iconName));
}

export function kbd(...keys: string[]): HTMLElement {
  return h('span', { class: 'kbd-group' }, ...keys.map((k) => h('kbd', { text: k })));
}

/** Render an accelerator like "Ctrl+Alt+T" as keycaps. */
export function accel(combo: string): HTMLElement {
  const parts = combo.split('+').map((p) => p.trim()).filter(Boolean);
  return kbd(...parts);
}

export function sparkline(values: number[], cls = 'spark'): HTMLElement {
  const el = h('span', { class: cls, attrs: { 'aria-hidden': 'true' } });
  const vals = values.slice(-18);
  const max = Math.max(1, ...vals);
  for (const v of vals) el.appendChild(h('i', { style: { height: `${Math.max(8, Math.round((v / max) * 100))}%` } }));
  return el;
}
