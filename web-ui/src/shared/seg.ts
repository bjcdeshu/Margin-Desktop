import { h } from './dom';
import { icon, type IconName } from './icons';

export interface SegOption<T extends string> {
  value: T;
  label: string;
  icon?: IconName;
  title?: string;
}

export interface Seg<T extends string> {
  readonly el: HTMLElement;
  value(): T;
  set(value: T, opts?: { silent?: boolean }): void;
  refresh(): void;
}

const live = new Set<() => void>();
let resizeBound = false;

export function refreshAllSegs(): void {
  requestAnimationFrame(() => live.forEach((fn) => fn()));
}

/** Spring Sliding Pill segmented control (no ✓ native segments). */
export function createSeg<T extends string>(opts: {
  options: ReadonlyArray<SegOption<T>>;
  value: T;
  ariaLabel: string;
  size?: 'sm' | 'md';
  onChange?: (value: T) => void;
}): Seg<T> {
  let current = opts.value;
  const thumb = h('span', { class: 'seg-thumb', attrs: { 'aria-hidden': 'true' } });
  const root = h('div', {
    class: `seg${opts.size === 'sm' ? ' sm' : ''}`,
    attrs: { role: 'radiogroup', 'aria-label': opts.ariaLabel },
  });
  root.appendChild(thumb);

  const buttons = opts.options.map((o) => {
    const b = h(
      'button',
      {
        class: 'seg-btn',
        attrs: { type: 'button', role: 'radio', title: o.title ?? null },
        data: { value: o.value },
        on: {
          click: () => {
            if (o.value !== current) set(o.value);
          },
          keydown: (e) => {
            if (e.key !== 'ArrowRight' && e.key !== 'ArrowLeft') return;
            e.preventDefault();
            const idx = opts.options.findIndex((x) => x.value === current);
            const next = opts.options[(idx + (e.key === 'ArrowRight' ? 1 : -1) + opts.options.length) % opts.options.length];
            if (next) {
              set(next.value);
              buttons.find((x) => x.dataset.value === next.value)?.focus();
            }
          },
        },
      },
      o.icon ? icon(o.icon, 'ic sm') : null,
      o.label,
    );
    root.appendChild(b);
    return b;
  });

  const place = (animate: boolean): void => {
    const btn = buttons.find((b) => b.dataset.value === current);
    if (!btn || !btn.offsetWidth) return;
    if (!animate) thumb.style.transition = 'none';
    thumb.style.width = `${btn.offsetWidth}px`;
    thumb.style.transform = `translateX(${btn.offsetLeft}px)`;
    if (!animate) {
      void thumb.offsetWidth;
      thumb.style.transition = '';
    }
  };

  const paint = (): void => {
    for (const b of buttons) {
      const on = b.dataset.value === current;
      b.classList.toggle('on', on);
      b.setAttribute('aria-checked', String(on));
      b.tabIndex = on ? 0 : -1;
    }
  };

  function set(value: T, o?: { silent?: boolean }): void {
    if (!opts.options.some((x) => x.value === value)) return;
    const changed = value !== current;
    current = value;
    paint();
    place(true);
    if (changed && !o?.silent) opts.onChange?.(value);
  }

  paint();
  const refresh = (): void => place(false);
  live.add(refresh);
  if (!resizeBound && typeof window !== 'undefined') {
    resizeBound = true;
    window.addEventListener('resize', refreshAllSegs);
  }
  requestAnimationFrame(refresh);

  return { el: root, value: () => current, set, refresh };
}
