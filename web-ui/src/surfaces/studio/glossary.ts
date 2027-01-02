import type { GlossaryEntry, StudioSnapshotMsg } from '../../shared/contract';
import { toast } from '../../shared/controls';
import { h, setText } from '../../shared/dom';
import { icon } from '../../shared/icons';
import type { Panel, StudioEnv } from './types';

export function filterGlossary(list: GlossaryEntry[], q: string): GlossaryEntry[] {
  const needle = q.trim().toLowerCase();
  if (!needle) return list;
  return list.filter((g) => g.k.toLowerCase().includes(needle) || (g.v ?? '').toLowerCase().includes(needle) || (g.domain ?? '').toLowerCase().includes(needle));
}

/** Terms are unique per (k, domain); the same k may exist in several domains. */
export function termKey(g: Pick<GlossaryEntry, 'k' | 'domain'>): string {
  return `${g.k}\u0000${g.domain ?? ''}`;
}

export function createGlossaryPanel(env: StudioEnv): Panel {
  let entries: GlossaryEntry[] = [];
  let armed: string | null = null;
  const countPill = h('span', { class: 'pill' });
  const search = h('input', { class: 'field search', attrs: { type: 'search', placeholder: '搜索原文、译法或领域', 'aria-label': '搜索术语', spellcheck: 'false' } });
  const list = h('div', { class: 'gl-list', attrs: { role: 'list' } });
  const empty = h('div', { class: 'gl-empty' });
  const tip = h('div', { class: 'gl-tip' }, icon('bulb', 'ic sm'), '支持按领域隔离 · 留空译法即保留原词 · 译文卡片点「+ 存术语」也可随时收录');

  const k = h('input', { class: 'field', attrs: { type: 'text', placeholder: '原文 · 如 KV Cache', 'aria-label': '原文', maxlength: 120, spellcheck: 'false' } });
  const v = h('input', { class: 'field', attrs: { type: 'text', placeholder: '译法 · 留空 = 保留原词', 'aria-label': '译法', maxlength: 120, spellcheck: 'false' } });
  const d = h('input', { class: 'field', attrs: { type: 'text', placeholder: '领域 · 可选', 'aria-label': '领域', maxlength: 40, spellcheck: 'false' } });
  const addBtn = h('button', { class: 'btn-primary', attrs: { type: 'submit', disabled: true } }, icon('plus', 'ic sm'), h('span', { text: '添加' }));
  k.addEventListener('input', () => (addBtn.disabled = !k.value.trim()));
  const form = h(
    'form',
    {
      class: 'bento gl-form',
      on: {
        submit: (e) => {
          e.preventDefault();
          const key = k.value.trim();
          if (!key) return;
          const entry: GlossaryEntry = { k: key, v: v.value.trim(), caseSensitive: false, enabled: true };
          if (d.value.trim()) entry.domain = d.value.trim();
          env.send({ type: 'saveGlossaryTerm', entry });
          entries = [entry, ...entries.filter((g) => termKey(g) !== termKey(entry))];
          k.value = '';
          v.value = '';
          addBtn.disabled = true;
          render();
          toast('ok', entry.v ? `已添加：${entry.k} → ${entry.v}` : `已添加：${entry.k}（保留原词）`);
          k.focus();
        },
      },
    },
    k,
    v,
    d,
    addBtn,
  );

  search.addEventListener('input', () => render());

  const el = h(
    'div',
    { class: 'panel', data: { panel: 'terms' } },
    h('div', { class: 'st-head' }, h('div', null, h('div', { class: 'st-eyebrow', text: '术语' }), h('h2', { text: '术语库' })), h('div', { class: 'st-pills' }, countPill)),
    h('div', { class: 'st-label' }, '添加术语', h('span', { class: 'aside', text: '译法留空即保留原词不翻译' })),
    form,
    h('div', { class: 'st-label gl-label' }, h('span', { text: '全部术语' }), h('span', { class: 'flex' }), search),
    h('div', { class: 'bento gl-card' }, h('div', { class: 'trow h' }, h('span', { text: '原文' }), h('span', { text: '译法' }), h('span', { text: '领域' }), h('span')), list, empty, tip),
  );

  function render(): void {
    const keep = entries.filter((g) => !g.v).length;
    countPill.replaceChildren(h('b', { class: 'tnum', text: String(entries.length) }), ` 条 · 保留原词 ${keep}`);
    const shown = filterGlossary(entries, search.value);
    list.replaceChildren(
      ...shown.map((g) => {
        const id = termKey(g);
        const isArmed = armed === id;
        const label = g.domain ? `${g.k} · ${g.domain}` : g.k;
        const del = h(
          'button',
          {
            class: `icon-btn danger${isArmed ? ' armed' : ''}`,
            attrs: { type: 'button', title: isArmed ? '再次点击确认删除' : '删除', 'aria-label': `删除 ${label}` },
            on: {
              click: () => {
                if (!isArmed) {
                  armed = id;
                  render();
                  return;
                }
                armed = null;
                env.send({ type: 'deleteGlossaryTerm', k: g.k, domain: g.domain ?? null });
                entries = entries.filter((x) => termKey(x) !== id);
                render();
              },
            },
          },
          icon(isArmed ? 'check' : 'trash', 'ic sm'),
        );
        return h(
          'div',
          { class: `trow${g.enabled === false ? ' off' : ''}`, attrs: { role: 'listitem' } },
          h('span', { attrs: { title: g.k } }, h('code', { class: 'term', text: g.k })),
          h('span', { class: g.v ? '' : 'keep', text: g.v || '保留原词', attrs: { title: g.v } }),
          h('span', { class: 'muted', text: g.domain || '通用', attrs: { title: g.domain } }),
          del,
        );
      }),
    );
    const q = search.value.trim();
    empty.hidden = shown.length > 0;
    tip.hidden = !shown.length || shown.length > 5;
    setText(empty, entries.length ? `没有匹配「${q}」的术语` : '术语库还是空的 · 在译文卡片里点「+ 存术语」也能快速添加');
  }

  return {
    el,
    update(s: StudioSnapshotMsg) {
      entries = [...s.glossary];
      render();
    },
    onShow(opts) {
      if (opts?.focus === 'add') k.focus();
    },
  };
}
