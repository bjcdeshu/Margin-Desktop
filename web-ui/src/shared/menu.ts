import { h } from './dom';
import { icon } from './icons';

export interface MenuItem<T extends string> {
  value: T;
  label: string;
  hint?: string;
  disabled?: boolean;
}

let openClose: (() => void) | null = null;

export function closeMenus(): boolean {
  if (!openClose) return false;
  openClose();
  return true;
}

export function isMenuOpen(): boolean {
  return openClose !== null;
}

/** Lightweight glass popover list anchored to an element; keyboard navigable. */
export function openMenu<T extends string>(
  anchor: HTMLElement,
  items: ReadonlyArray<MenuItem<T>>,
  selected: T | null,
  onPick: (value: T) => void,
  opts: { align?: 'start' | 'end'; minWidth?: number } = {},
): () => void {
  closeMenus();
  const list = h('div', { class: 'menu', attrs: { role: 'listbox', tabindex: '-1' } });
  const rows = items.map((it) =>
    h(
      'button',
      {
        class: `menu-item${it.value === selected ? ' on' : ''}`,
        attrs: { type: 'button', role: 'option', 'aria-selected': String(it.value === selected), disabled: it.disabled ?? false },
        data: { value: it.value },
        on: {
          click: (e) => {
            e.stopPropagation();
            close();
            onPick(it.value);
          },
        },
      },
      h('span', { class: 'menu-label', text: it.label }),
      it.hint ? h('span', { class: 'menu-hint', text: it.hint }) : null,
      it.value === selected ? icon('check', 'ic sm menu-check') : null,
    ),
  );
  list.append(...rows);
  document.body.appendChild(list);

  const r = anchor.getBoundingClientRect();
  const vw = document.documentElement.clientWidth || window.innerWidth;
  const vh = document.documentElement.clientHeight || window.innerHeight;
  list.style.minWidth = `${Math.max(opts.minWidth ?? 0, r.width)}px`;
  const lw = list.offsetWidth || 180;
  const lh = list.offsetHeight || 200;
  let left = opts.align === 'end' ? r.right - lw : r.left;
  left = Math.max(8, Math.min(left, vw - lw - 8));
  let top = r.bottom + 6;
  if (top + lh > vh - 8 && r.top - lh - 6 > 8) top = r.top - lh - 6;
  list.style.left = `${left}px`;
  list.style.top = `${Math.max(8, top)}px`;
  anchor.setAttribute('aria-expanded', 'true');

  const focusIdx = Math.max(0, items.findIndex((i) => i.value === selected));
  requestAnimationFrame(() => rows[focusIdx]?.focus());

  const onDoc = (e: MouseEvent): void => {
    if (!list.contains(e.target as Node) && !anchor.contains(e.target as Node)) close();
  };
  const onKey = (e: KeyboardEvent): void => {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      close();
      anchor.focus();
      return;
    }
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      const idx = rows.indexOf(document.activeElement as HTMLButtonElement);
      const next = rows[(idx + (e.key === 'ArrowDown' ? 1 : -1) + rows.length) % rows.length];
      next?.focus();
    }
  };
  setTimeout(() => document.addEventListener('mousedown', onDoc), 0);
  document.addEventListener('keydown', onKey, true);
  window.addEventListener('blur', close);

  function close(): void {
    if (openClose !== close) return;
    openClose = null;
    list.remove();
    anchor.setAttribute('aria-expanded', 'false');
    document.removeEventListener('mousedown', onDoc);
    document.removeEventListener('keydown', onKey, true);
    window.removeEventListener('blur', close);
  }
  openClose = close;
  return close;
}

export interface Select<T extends string> {
  readonly el: HTMLButtonElement;
  set(value: T): void;
  setItems(items: ReadonlyArray<MenuItem<T>>): void;
  value(): T;
}

/** Borderless tonal select button backed by the glass menu. */
export function createSelect<T extends string>(opts: {
  items: ReadonlyArray<MenuItem<T>>;
  value: T;
  ariaLabel: string;
  onChange: (value: T) => void;
  class?: string;
  mono?: boolean;
}): Select<T> {
  let items = opts.items;
  let current = opts.value;
  const label = h('span', { class: 'select-label' });
  const btn = h(
    'button',
    {
      class: `select${opts.mono ? ' mono' : ''}${opts.class ? ` ${opts.class}` : ''}`,
      attrs: { type: 'button', 'aria-haspopup': 'listbox', 'aria-expanded': 'false', 'aria-label': opts.ariaLabel },
      on: {
        click: () => {
          if (btn.getAttribute('aria-expanded') === 'true') {
            closeMenus();
            return;
          }
          openMenu(btn, items, current, (v) => {
            if (v === current) return;
            current = v;
            paint();
            opts.onChange(v);
          });
        },
      },
    },
    label,
    icon('chev', 'ic sm select-chev'),
  );
  const paint = (): void => {
    const it = items.find((i) => i.value === current);
    label.textContent = it?.label ?? current;
    btn.title = it?.hint ?? it?.label ?? current;
  };
  paint();
  return {
    el: btn,
    set(v) {
      current = v;
      paint();
    },
    setItems(next) {
      items = next;
      paint();
    },
    value: () => current,
  };
}
