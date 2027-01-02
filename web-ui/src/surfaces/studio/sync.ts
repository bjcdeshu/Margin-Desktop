import type { HostToWebMessage, StudioSnapshotMsg, SyncDiffRow, SyncPreviewDiff } from '../../shared/contract';
import { createSwitch, toast } from '../../shared/controls';
import { h, setText } from '../../shared/dom';
import { fmtRelative } from '../../shared/format';
import { icon } from '../../shared/icons';
import type { Panel, StudioEnv } from './types';

const CATEGORY_LABEL: Record<string, string> = {
  provider: '通道',
  providers: '通道',
  routing: '场景路由',
  route: '场景路由',
  glossary: '术语',
  assistant: '提示词',
  assistants: '提示词',
  settings: '偏好',
  style: '风格指南',
};

const OP: Record<string, { sym: string; cls: string }> = {
  add: { sym: '+', cls: 'add' },
  mod: { sym: '~', cls: 'mod' },
  del: { sym: '−', cls: 'del' },
  same: { sym: '=', cls: 'eq' },
};

export function groupRows(rows: SyncDiffRow[]): Array<{ category: string; rows: SyncDiffRow[] }> {
  const map = new Map<string, SyncDiffRow[]>();
  for (const r of rows) {
    const cat = r.kind === 'same' ? '__same' : r.category;
    const list = map.get(cat) ?? [];
    list.push(r);
    map.set(cat, list);
  }
  const groups = [...map.entries()].map(([category, rs]) => ({ category, rows: rs }));
  groups.sort((a, b) => (a.category === '__same' ? 1 : 0) - (b.category === '__same' ? 1 : 0));
  return groups;
}

export function changeCount(d: SyncPreviewDiff): number {
  return d.rows.filter((r) => r.kind !== 'same').length;
}

type Phase = 'idle' | 'previewing' | 'ready' | 'applying';

function syncGuide(): HTMLElement {
  const row = (marker: Node, title: string, first: string, second: string) => h(
    'li', null, marker, h('div', null, h('b', { text: title }), h('div', { text: first }), h('div', { text: second })),
  );
  const step = (n: number) => h('span', { class: 'step-number', text: String(n) });
  return h(
    'div', { class: 'sync-guide' },
    h(
      'section', { class: 'bento' },
      h('h3', { text: '3 步安全同步流程' }),
      h('ol', null,
        row(step(1), '导出配置', '在浏览器打开 Margin → 迁移与诊断。', '导出文件或复制配置 JSON。'),
        row(step(2), '预览变更', '在上方选择文件或粘贴 JSON。', '逐项核对通道、路由和术语的差异。'),
        row(step(3), '确认应用', '自动备份原配置到 settings.json.bak。', '密钥由 Windows DPAPI 加密保存。'),
      ),
    ),
    h(
      'section', { class: 'bento' },
      h('h3', { text: '本机安全边界与直连宿主' }),
      h('ul', null,
        row(icon('chrome'), 'Chrome Native Messaging', '桌面端直连协议已就绪。', '宿主名为 com.margin.desktop。'),
        row(icon('monitor'), '仅在本机同步', '配置比对和导入都在这台电脑上完成。', '同步过程不经云端。'),
        row(icon('shield'), '接口变更双重确认', '覆盖接口地址和沿用旧密钥默认均关闭。', '如需启用，请分别确认。'),
      ),
    ),
  );
}

export function createSyncPanel(env: StudioEnv): Panel {
  let phase: Phase = 'idle';
  let preserveCredentials = true;
  let allowEndpointChange = false;
  const sourceSub = h('div', { class: 'sync-s' });
  const sourceTitle = h('div', { class: 'sync-t', text: 'Chrome · Margin 扩展' });

  const paste = h('textarea', {
    class: 'field paste',
    attrs: { rows: 7, spellcheck: 'false', placeholder: '在浏览器 Margin → 迁移与诊断 → 复制配置 JSON，然后粘贴到这里', 'aria-label': '配置 JSON' },
  });
  const pasteErr = h('span', { class: 'paste-err' });
  const previewBtn = h(
    'button',
    { class: 'btn-primary', attrs: { type: 'button', disabled: true }, on: { click: () => requestPreview() } },
    icon('eye', 'ic sm'),
    h('span', { text: '预览变更' }),
  );
  paste.addEventListener('input', () => {
    previewBtn.disabled = !paste.value.trim() || phase === 'previewing';
    setText(pasteErr, '');
  });
  const pasteWrap = h(
    'div',
    { class: 'collapse shut', attrs: { id: 'sync-paste' } },
    h('div', { class: 'collapse-inner' }, h('div', { class: 'paste-box' }, paste, h('div', { class: 'paste-foot' }, pasteErr, h('span', { class: 'flex' }), previewBtn))),
  );
  const pasteToggle = h(
    'button',
    {
      class: 'ghost-btn',
      attrs: { type: 'button', 'aria-expanded': 'false', 'aria-controls': 'sync-paste' },
      on: { click: () => setPasteOpen(pasteWrap.classList.contains('shut')) },
    },
    icon('clipboard', 'ic sm'),
    h('span', { text: '粘贴 JSON' }),
  );
  const pickBtn = h(
    'button',
    { class: 'btn-primary', attrs: { type: 'button' }, on: { click: () => env.send({ type: 'pickImportFile' }) } },
    icon('file', 'ic sm'),
    h('span', { text: '选择导出文件…' }),
  );

  const previewHost = h('div', { class: 'preview-host' });
  const guide = syncGuide();
  const resultBanner = h('div', { class: 'apply-result', attrs: { role: 'status' } });
  resultBanner.hidden = true;

  const el = h(
    'div',
    { class: 'panel', data: { panel: 'sync' } },
    h('div', { class: 'st-head' }, h('div', null, h('div', { class: 'st-eyebrow', text: '同步' }), h('h2', { text: '浏览器同步' }))),
    h(
      'div',
      { class: 'bento src-card' },
      h('div', { class: 'sync-head' }, h('span', { class: 'app-ic' }, icon('chrome', 'ic lg')), h('div', { class: 'sync-titles' }, sourceTitle, sourceSub), h('span', { class: 'flex' }), pasteToggle, pickBtn),
      pasteWrap,
    ),
    resultBanner,
    guide,
    previewHost,
  );

  function setPasteOpen(open: boolean): void {
    pasteWrap.classList.toggle('shut', !open);
    pasteToggle.setAttribute('aria-expanded', String(open));
    if (open) requestAnimationFrame(() => paste.focus());
  }

  function requestPreview(): void {
    const raw = paste.value.trim();
    if (!raw) return;
    try {
      JSON.parse(raw);
    } catch (err) {
      setText(pasteErr, `不是有效的 JSON：${(err as Error).message.slice(0, 80)}`);
      return;
    }
    phase = 'previewing';
    resultBanner.hidden = true;
    previewBtn.disabled = true;
    setText(previewBtn.querySelector('span')!, '正在生成预览…');
    env.send({ type: 'previewImportJson', rawJson: raw });
    renderPreview();
  }

  function renderPreview(): void {
    const pending = env.store.pendingPreview;
    guide.hidden = phase !== 'idle' || !!pending;
    if (phase === 'previewing' && !pending) {
      previewHost.replaceChildren(h('div', { class: 'bento preview-wait' }, h('i', { class: 'att-spin' }), '正在比对当前配置…'));
      return;
    }
    if (!pending) {
      previewHost.replaceChildren();
      return;
    }
    const d = pending.diff;
    const n = changeCount(d);
    const same = d.rows.filter((r) => r.kind === 'same').length;

    const tiles = h(
      'div',
      { class: 'diff-sum' },
      tile(`+${d.providersAdded}`, '新增通道', 'add'),
      tile(`~${d.providersUpdated}`, '更新通道', 'mod'),
      tile(`~${d.routingChanged}`, '路由变更', 'mod'),
      tile(`+${d.glossaryAdded + d.glossaryUpdated}`, '术语', 'add'),
      tile(String(d.conflicts), '冲突', d.conflicts ? 'warn' : ''),
    );

    const notes: HTMLElement[] = [];
    const endpointRisk = d.endpointChangeWarnings.length > 0;
    if (endpointRisk) {
      // Changed endpoints need two explicit, independent opt-ins; neither is on by default.
      const allowSw = createSwitch({
        value: allowEndpointChange,
        ariaLabel: '允许覆盖接口地址',
        onChange: (on) => {
          allowEndpointChange = on;
          setText(confirmNote, confirmHint());
        },
      });
      const keysSw = createSwitch({
        value: preserveCredentials,
        ariaLabel: '同时保留旧密钥到新接口',
        onChange: (on) => {
          preserveCredentials = on;
          setText(confirmNote, confirmHint());
        },
      });
      notes.push(
        h(
          'div',
          { class: 'warn-box' },
          h('div', { class: 'warn-head' }, icon('alert', 'ic sm'), h('b', { text: '接口地址将被修改' })),
          h('ul', null, ...d.endpointChangeWarnings.map((w) => h('li', { class: 'mono', text: w }))),
          h(
            'div',
            { class: 'consent-row' },
            h('div', { class: 'pref-l' }, h('span', { class: 'nm', text: '允许覆盖接口地址' }), h('span', { class: 'sub', text: '默认关闭 · 关闭时保留本机现有接口地址，仅导入其余变更' })),
            allowSw.el,
          ),
          h(
            'div',
            { class: 'consent-row' },
            h('div', { class: 'pref-l' }, h('span', { class: 'nm', text: '同时保留旧密钥到新接口' }), h('span', { class: 'sub', text: '默认关闭 · 避免把本机已有密钥发送到新的地址' })),
            keysSw.el,
          ),
        ),
      );
    } else if (d.hasSecrets) {
      const sw = createSwitch({ value: preserveCredentials, ariaLabel: '保留本机已有密钥', onChange: (on) => (preserveCredentials = on) });
      notes.push(
        h(
          'div',
          { class: 'opt-row' },
          icon('shield', 'ic sm ok-ic'),
          h('div', { class: 'pref-l' }, h('span', { class: 'nm', text: '保留本机已有密钥' }), h('span', { class: 'sub', text: '导入文件含 API Key · 新密钥将以 DPAPI 本机加密保存' })),
          sw.el,
        ),
      );
    }
    if (d.unsupportedFields.length) {
      notes.push(h('div', { class: 'unsupported' }, icon('alert', 'ic sm'), h('span', { text: `以下字段桌面端暂不支持，将被忽略：${d.unsupportedFields.join('、')}` })));
    }

    const groups = groupRows(d.rows).map((g) =>
      h(
        'div',
        { class: 'dgrp' },
        h(
          'div',
          { class: 'dgrp-h' },
          h('span', { text: g.category === '__same' ? '保持不变' : CATEGORY_LABEL[g.category] ?? g.category }),
          h('span', { class: 'n', text: String(g.rows.length) }),
        ),
        ...g.rows.map((r) => {
          const op = OP[r.kind] ?? { sym: '·', cls: 'eq' };
          return h(
            'div',
            { class: `drow ${op.cls}` },
            h('span', { class: `op ${op.cls}`, text: op.sym }),
            h('span', { class: 'dl', text: r.label }),
            r.detail ? h('span', { class: 'd mono', text: r.detail }) : null,
          );
        }),
      ),
    );

    const confirmNote = h('span', { class: 'confirm-note', text: confirmHint() });
    const confirmBtn = h(
      'button',
      {
        class: 'btn-primary',
        attrs: { type: 'button', disabled: phase === 'applying' || n === 0 },
        on: {
          click: () => {
            const p = env.store.pendingPreview;
            if (!p) return;
            phase = 'applying';
            env.send({ type: 'confirmImportJson', rawJson: p.rawJson, preserveCredentials, allowEndpointChange });
            renderPreview();
          },
        },
      },
      phase === 'applying' ? h('i', { class: 'att-spin on-solid' }) : icon('check', 'ic sm'),
      h('span', { text: phase === 'applying' ? '正在应用…' : n ? `确认应用 ${n} 项变更` : '没有需要应用的变更' }),
    );

    previewHost.replaceChildren(
      h('div', { class: 'st-label' }, '变更预览', h('span', { class: 'aside', text: `${d.sourceLabel || '导入文件'} · schema v${d.schemaVersion} · ${n} 项变更 · ${same} 项不变` })),
      tiles,
      ...notes,
      h('div', { class: 'bento diff-list' }, ...(groups.length ? groups : [h('div', { class: 'gl-empty', text: '与当前配置完全一致' })])),
      h(
        'div',
        { class: 'apply-bar' },
        icon('shield', 'ic sm ok-ic'),
        confirmNote,
        h('span', { class: 'flex' }),
        h('button', {
          class: 'ghost-btn',
          attrs: { type: 'button', disabled: phase === 'applying' },
          text: '放弃',
          on: {
            click: () => {
              env.store.pendingPreview = null;
              phase = 'idle';
              renderPreview();
              env.repaint();
            },
          },
        }),
        confirmBtn,
      ),
    );

    function confirmHint(): string {
      const base = '导入前自动备份为 settings.json.bak，可随时回滚';
      if (!endpointRisk) return base;
      if (!allowEndpointChange) return `${base} · 接口地址变更将被跳过`;
      if (!preserveCredentials) return `${base} · 新接口不会沿用旧密钥`;
      return `${base} · 旧密钥将用于新接口`;
    }
  }

  function tile(value: string, label: string, cls: string): HTMLElement {
    return h('div', { class: 'diff-item' }, h('b', { class: cls, text: value }), h('span', { text: label }));
  }

  function update(s: StudioSnapshotMsg): void {
    const ver = s.desktop.lastSyncWebVersion ? ` v${s.desktop.lastSyncWebVersion.replace(/^v/i, '')}` : '';
    setText(sourceTitle, `Chrome · Margin 扩展${ver}`);
    const rel = fmtRelative(s.desktop.lastSyncAtUtc);
    setText(sourceSub, rel ? `上次同步 ${rel} · 本机到本机，不经任何服务器` : '尚未同步 · 选择扩展导出的 JSON 文件，或直接粘贴');
  }

  renderPreview();

  return {
    el,
    update,
    onShow(opts) {
      if (opts?.focus === 'paste') setPasteOpen(true);
    },
    handle(msg: HostToWebMessage) {
      if (msg.type === 'importPreviewReady') {
        env.store.pendingPreview = { diff: msg.diff, rawJson: msg.rawJson };
        phase = 'ready';
        allowEndpointChange = false;
        // Only keep existing keys by default when no endpoint is being redirected.
        preserveCredentials = msg.diff.endpointChangeWarnings.length === 0;
        resultBanner.hidden = true;
        previewBtn.disabled = !paste.value.trim();
        setText(previewBtn.querySelector('span')!, '预览变更');
        renderPreview();
        env.repaint();
      } else if (msg.type === 'importApplied') {
        resultBanner.hidden = false;
        resultBanner.className = `apply-result ${msg.ok ? 'ok' : 'err'}`;
        resultBanner.replaceChildren(icon(msg.ok ? 'check' : 'alert', 'ic sm'), h('span', { text: msg.message || (msg.ok ? '已应用' : '应用失败') }));
        if (msg.ok) {
          env.store.pendingPreview = null;
          phase = 'idle';
          paste.value = '';
          previewBtn.disabled = true;
          setPasteOpen(false);
          toast('ok', msg.message || '配置已同步');
        } else {
          phase = env.store.pendingPreview ? 'ready' : 'idle';
        }
        renderPreview();
        env.repaint();
      } else if (msg.type === 'toast' && phase === 'previewing' && msg.level === 'error') {
        phase = 'idle';
        previewBtn.disabled = !paste.value.trim();
        setText(previewBtn.querySelector('span')!, '预览变更');
        renderPreview();
      }
    },
  };
}
