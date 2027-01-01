import type { GlossaryEntry, SendFn } from './contract';
import { h } from './dom';
import { icon } from './icons';

export interface GlossaryPopover {
  readonly open: boolean;
  show(prefillK?: string): void;
  close(): boolean;
}

/**
 * Inline "+ 存术语" quick-add: 原文 k, 译法 v (empty = keep original), 领域.
 * Mounted inside the surface so it always fits in the borderless window.
 */
export function createGlossaryPopover(host: HTMLElement, send: SendFn, onSaved?: (entry: GlossaryEntry) => void): GlossaryPopover {
  let el: HTMLElement | null = null;

  const close = (): boolean => {
    if (!el) return false;
    el.remove();
    el = null;
    return true;
  };

  const show = (prefillK = ''): void => {
    close();
    const k = h('input', { class: 'field', attrs: { type: 'text', placeholder: '如 KV Cache', 'aria-label': '原文', maxlength: 120, spellcheck: 'false' } });
    const v = h('input', { class: 'field', attrs: { type: 'text', placeholder: '留空 = 保留原词不翻译', 'aria-label': '译法', maxlength: 120, spellcheck: 'false' } });
    const domain = h('input', { class: 'field', attrs: { type: 'text', placeholder: '可选 · 如 AI / 医学', 'aria-label': '领域', maxlength: 40, spellcheck: 'false' } });
    k.value = prefillK.trim().slice(0, 120);

    const save = h(
      'button',
      { class: 'btn-primary', attrs: { type: 'submit' } },
      icon('plus', 'ic sm'),
      h('span', { text: '存入术语库' }),
    );
    const syncState = (): void => {
      save.disabled = !k.value.trim();
    };
    k.addEventListener('input', syncState);
    syncState();

    const form = h(
      'form',
      {
        class: 'popover glossary-pop',
        attrs: { role: 'dialog', 'aria-label': '存术语' },
        on: {
          submit: (e) => {
            e.preventDefault();
            const key = k.value.trim();
            if (!key) return;
            const entry: GlossaryEntry = { k: key, v: v.value.trim(), caseSensitive: false, enabled: true };
            const d = domain.value.trim();
            if (d) entry.domain = d;
            send({ type: 'saveGlossaryTerm', entry });
            onSaved?.(entry);
            close();
          },
          keydown: (e) => {
            if (e.key === 'Escape') {
              e.preventDefault();
              e.stopPropagation();
              close();
            }
          },
        },
      },
      h('div', { class: 'popover-title' }, '存术语', h('span', { class: 'muted', text: '下次翻译自动套用' })),
      h(
        'div',
        { class: 'form-grid' },
        h('div', { class: 'form-row' }, h('label', { text: '原文' }), k),
        h('div', { class: 'form-row' }, h('label', { text: '译法' }), v),
        h('div', { class: 'form-row' }, h('label', { text: '领域' }), domain),
      ),
      h(
        'div',
        { class: 'form-actions' },
        h('span', { class: 'flex' }),
        h('button', { class: 'ghost-btn', attrs: { type: 'button' }, text: '取消', on: { click: () => close() } }),
        save,
      ),
    );
    el = form;
    host.appendChild(form);
    requestAnimationFrame(() => (k.value ? v : k).focus());
  };

  return {
    get open() {
      return el !== null;
    },
    show,
    close,
  };
}
