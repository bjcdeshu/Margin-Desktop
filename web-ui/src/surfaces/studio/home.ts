import type { ChannelHealthCard, StudioSnapshotMsg } from '../../shared/contract';
import { accel, createSwitch, sparkline } from '../../shared/controls';
import { h, setText } from '../../shared/dom';
import { fmtBytes, fmtCount, fmtMb, fmtRelative, splitMs } from '../../shared/format';
import { icon } from '../../shared/icons';
import { remainingCooldown, type Panel, type StudioEnv } from './types';

function bigNumber(value: string, unit?: string): HTMLElement {
  return h('span', { class: 'big' }, value, unit ? h('small', { text: unit }) : null);
}

function latencyVerdict(ms: number): string {
  if (ms < 1500) return '流畅';
  if (ms < 2500) return '正常';
  if (ms < 5000) return '偏慢';
  return '很慢';
}

export function createHomePanel(env: StudioEnv): Panel {
  const title = h('h2', null, h('span', { class: 'ed', text: 'Margin' }), ' Desktop');
  const pills = h('div', { class: 'st-pills' });
  const healthGrid = h('div', { class: 'grid-health' });
  const kpis = h('div', { class: 'grid4' });
  const syncCard = h('div', { class: 'bento sync-card' });
  const keysCard = h('div', { class: 'bento' });
  const maxCool = new Map<string, number>();
  const coolNodes: Array<{ card: ChannelHealthCard; num: HTMLElement; fill: HTMLElement; status: HTMLElement; root: HTMLElement }> = [];
  let clearArmed = 0;

  const yieldSwitch = createSwitch({
    value: true,
    ariaLabel: '浏览器前台自动礼让',
    onChange: (on) => env.send({ type: 'updateSettings', patch: { browserAutoYield: on } }),
  });
  const cacheValue = h('span', { class: 'mono tnum' });
  const clearBtn = h('button', {
    class: 'ghost-btn',
    attrs: { type: 'button' },
    text: '清除',
    on: {
      click: () => {
        if (!clearArmed) {
          clearBtn.textContent = '确认清除？';
          clearBtn.classList.add('danger');
          clearArmed = window.setTimeout(disarm, 3000);
          return;
        }
        disarm();
        env.send({ type: 'clearCache' });
      },
    },
  });
  function disarm(): void {
    clearTimeout(clearArmed);
    clearArmed = 0;
    clearBtn.textContent = '清除';
    clearBtn.classList.remove('danger');
  }

  const el = h(
    'div',
    { class: 'panel', data: { panel: 'home' } },
    h('div', { class: 'st-head' }, h('div', null, h('div', { class: 'st-eyebrow', text: '运行总览' }), title), pills),
    h('div', { class: 'st-label' }, '通道健康与熔断', h('span', { class: 'aside', text: '失败自动熔断 · 冷却后半开探测' })),
    healthGrid,
    h('div', { class: 'st-label' }, '今日', h('span', { class: 'aside', text: '本机统计 · 不上传' })),
    kpis,
    h('div', { class: 'grid2' }, syncCard, keysCard),
  );

  function healthCard(card: ChannelHealthCard, s: StudioSnapshotMsg): HTMLElement {
    const c = card.circuit;
    const statusEl = h('span', { class: 'status' });
    const root = h('div', { class: 'bento ch-card' });
    const top = h('div', { class: 'ch-top' }, h('span', { text: card.slotLabel }), statusEl);
    const model = h('div', { class: 'ch-model' }, h('span', { class: 'ch-prov', text: card.providerName || card.providerId }), h('span', { class: 'mdl', text: card.model }));
    const metric = h('div', { class: 'ch-metric' });
    const foot = h('div', { class: 'ch-foot' });

    if (c.state === 'cooling') {
      const rem = remainingCooldown(c, env.store.snapshotAt, Date.now());
      const key = card.providerId + card.slotLabel;
      maxCool.set(key, Math.max(maxCool.get(key) ?? 0, rem, c.remainingSecs ?? 0));
      const num = bigNumber(String(rem), 's');
      const fill = h('span', { class: 'cool-fill' });
      metric.append(num, h('span', { class: 'cool-track' }, fill));
      root.classList.add('cool');
      coolNodes.push({ card, num, fill, status: statusEl, root });
      foot.append(icon('arrow', 'ic sm'), card.fallbackLabel ? h('span', null, '自动兜底 ', h('b', { text: card.fallbackLabel })) : h('span', { text: c.reason || card.statusSummary }));
      paintCooling(statusEl, rem);
      fill.style.width = `${Math.min(100, (rem / Math.max(1, maxCool.get(key) ?? rem)) * 100)}%`;
    } else {
      const p = splitMs(card.p50Ms);
      metric.append(p ? bigNumber(p.value, p.unit) : bigNumber('—'));
      if (card.recentLatenciesMs.length) metric.append(sparkline(card.recentLatenciesMs));
      else metric.append(h('span', { class: 'spark-empty', text: '暂无样本' }));
      if (c.state === 'half-open') {
        statusEl.className = 'status warn';
        statusEl.replaceChildren(h('i', { class: 'dot warn' }), '探测中');
      } else {
        statusEl.className = 'status ok';
        statusEl.replaceChildren(h('i', { class: 'dot ok' }), '可用');
      }
      foot.append(h('b', { text: card.statusSummary || (card.p50Ms !== null ? latencyVerdict(card.p50Ms) : '等待首次调用') }));
      if (card.fallbackLabel) foot.append(h('span', { class: 'muted', text: ` · 兜底 ${card.fallbackLabel}` }));
    }
    root.append(top, model, metric, foot);
    void s;
    return root;
  }

  function paintCooling(statusEl: HTMLElement, rem: number): void {
    if (rem > 0) {
      statusEl.className = 'status warn';
      statusEl.replaceChildren(h('i', { class: 'dot warn' }), `冷却中 · ${rem}s`);
    } else {
      statusEl.className = 'status warn';
      statusEl.replaceChildren(h('i', { class: 'dot warn' }), '半开探测中');
    }
  }

  function kpi(label: string, value: HTMLElement, sub: HTMLElement | string, extra?: HTMLElement | null): HTMLElement {
    return h('div', { class: 'bento kpi' }, h('div', { class: 'k-l', text: label }), value, extra ?? null, typeof sub === 'string' ? h('div', { class: 'k-s', text: sub }) : sub);
  }

  function renderSync(s: StudioSnapshotMsg): void {
    const d = s.desktop;
    const ver = d.lastSyncWebVersion ? ` v${d.lastSyncWebVersion.replace(/^v/i, '')}` : '';
    const rel = fmtRelative(d.lastSyncAtUtc);
    const pending = env.store.pendingPreview?.diff ?? null;
    const syncBtn = h(
      'button',
      {
        class: 'btn-primary',
        attrs: { type: 'button', title: '从浏览器扩展导出的配置文件同步，应用前会先预览变更' },
        on: {
          click: () => {
            env.send({ type: 'pickImportFile' });
            env.goto('sync');
          },
        },
      },
      icon('sync', 'ic sm'),
      h('span', { text: '立即同步' }),
    );
    const head = h(
      'div',
      { class: 'sync-head' },
      h('span', { class: 'app-ic' }, icon('chrome', 'ic lg')),
      h(
        'div',
        { class: 'sync-titles' },
        h('div', { class: 'sync-t', text: `同步自 Chrome Margin${ver}` }),
        h('div', { class: 'sync-s', text: rel ? `上次同步 ${rel}` : '尚未同步 · 一键沿用浏览器扩展的通道、路由与术语' }),
      ),
      h('span', { class: 'flex' }),
      syncBtn,
    );
    const children: HTMLElement[] = [head];
    if (pending) {
      children.push(
        h(
          'div',
          { class: 'diff-sum' },
          diffTile(`+${pending.providersAdded}`, '新增通道', 'add'),
          diffTile(`~${pending.providersUpdated + pending.routingChanged}`, '通道 / 路由变更', 'mod'),
          diffTile(`+${pending.glossaryAdded + pending.glossaryUpdated}`, '术语', 'add'),
          diffTile(String(pending.conflicts), '冲突', pending.conflicts ? 'warn' : ''),
        ),
        h(
          'div',
          { class: 'sync-note' },
          icon('alert', 'ic sm warn-ic'),
          h('span', { text: '有一份变更预览等待确认' }),
          h('button', { class: 'link', attrs: { type: 'button' }, on: { click: () => env.goto('sync') } }, '查看并确认', icon('arrow', 'ic sm')),
        ),
      );
    } else {
      children.push(
        h(
          'div',
          { class: 'sync-note' },
          icon('shield', 'ic sm ok-ic'),
          h('span', { text: 'API Key 仅以 DPAPI 本机加密 · 应用前必先预览' }),
          h('button', { class: 'link', attrs: { type: 'button' }, on: { click: () => env.goto('sync', { focus: 'paste' }) } }, '粘贴 JSON', icon('arrow', 'ic sm')),
        ),
      );
    }
    syncCard.replaceChildren(...children);
  }

  function diffTile(value: string, label: string, cls: string): HTMLElement {
    return h('div', { class: 'diff-item' }, h('b', { class: cls, text: value }), h('span', { text: label }));
  }

  function renderKeys(s: StudioSnapshotMsg): void {
    const hk = s.desktop.hotkeys;
    const row = (combo: HTMLElement, label: string): HTMLElement => h('div', { class: 'key-row' }, h('span', { class: 'kc' }, combo), h('span', { text: label }));
    yieldSwitch.set(s.desktop.browserAutoYield);
    setText(cacheValue, fmtBytes(s.runtime.cacheBytes));
    keysCard.replaceChildren(
      h(
        'div',
        { class: 'keys' },
        row(accel(hk.regionTranslate), '屏幕框选直译'),
        row(accel(hk.quickWindow), '快捷双栏'),
        row(accel(hk.directSelection), '划词直译'),
        row(h('span', { class: 'kbd-group' }, h('kbd', { text: 'Space' }), h('span', { class: 'x', text: '×3' })), '输入框内译写'),
      ),
      h(
        'div',
        { class: 'bd' },
        h('div', { class: 'bd-row' }, h('span', { text: '浏览器前台自动礼让' }), h('span', { class: 'v' }, h('span', { class: 'v-text', text: s.desktop.browserAutoYield ? '已开启' : '已关闭' }), yieldSwitch.el)),
        h('div', { class: 'bd-row' }, h('span', { text: 'DPAPI 加密缓存' }), h('span', { class: 'v' }, cacheValue, clearBtn)),
      ),
    );
  }

  function update(s: StudioSnapshotMsg): void {
    const rt = s.runtime;
    title.replaceChildren(h('span', { class: 'ed', text: 'Margin' }), ` Desktop v${rt.version.replace(/^v/i, '')}`);

    const hooksBtn = h(
      'button',
      {
        class: `pill pill-btn${rt.hooksPaused ? ' warn' : ''}`,
        attrs: { type: 'button', title: rt.hooksPaused ? '恢复划词与输入译写' : '临时暂停全局划词与输入译写' },
        on: { click: () => env.send({ type: 'updateSettings', patch: { pausedHooks: !rt.hooksPaused } }) },
      },
      icon(rt.hooksPaused ? 'zap' : 'pause', 'ic sm'),
      rt.hooksPaused ? '已暂停 · 点击恢复' : '暂停',
    );
    pills.replaceChildren(
      h(
        'span',
        { class: 'pill' },
        h('i', { class: rt.connectedWinshun ? 'dot ok' : 'dot' }),
        rt.connectedWinshun ? '已连接 ' : '未连接 ',
        h('b', { text: 'Win顺' }),
        ' · ',
        h('span', { class: 'mono tnum', text: fmtMb(rt.workingSetMb) }),
      ),
      h(
        'span',
        { class: 'pill' },
        h('i', { class: rt.ocrLoaded ? 'dot ok' : 'dot idle' }),
        h('b', { text: rt.ocrEngineLabel || 'OCR' }),
        rt.ocrLoaded ? ' 已加载 · 空闲自动卸载' : ' 就绪 · 空闲自动卸载',
      ),
      hooksBtn,
    );

    coolNodes.length = 0;
    healthGrid.replaceChildren(
      ...(s.healthCards.length
        ? s.healthCards.map((c) => healthCard(c, s))
        : [h('div', { class: 'bento empty-card' }, h('span', { text: '还没有配置通道' }), h('button', { class: 'link', attrs: { type: 'button' }, on: { click: () => env.goto('sync') } }, '从浏览器同步', icon('arrow', 'ic sm')))]),
    );

    const t = s.todayStats;
    const otherRuns = Math.max(0, t.totalRuns - t.selectionRuns - t.inputRuns);
    const breakdown = h('div', { class: 'k-s' }, '划词 ', h('b', { text: fmtCount(t.selectionRuns) }), ' · 输入 ', h('b', { text: fmtCount(t.inputRuns) }));
    if (otherRuns > 0) breakdown.append(' · 快翻 ', h('b', { text: fmtCount(otherRuns) }));
    const avg = splitMs(t.avgLatencyMs);
    const scale = t.avgLatencyMs !== null && t.avgLatencyMs !== undefined
      ? h('div', { class: 'scale', attrs: { title: '绿色 < 1.5s · 琥珀 < 2.5s · 红色更慢' } }, h('i', { style: { left: `${Math.min(97, (t.avgLatencyMs / 4000) * 100)}%` } }))
      : null;
    kpis.replaceChildren(
      kpi('译写次数', bigNumber(fmtCount(t.totalRuns)), breakdown),
      kpi(
        '平均响应',
        avg ? bigNumber(avg.value, avg.unit) : bigNumber('—'),
        avg ? h('div', { class: 'k-s' }, h('b', { text: latencyVerdict(t.avgLatencyMs!) }), ' · 低于 2.5s 即无感') : h('div', { class: 'k-s', text: '暂无样本' }),
        scale,
      ),
      kpi('术语命中', bigNumber(fmtCount(t.glossaryHits)), h('div', { class: 'k-s' }, '保留原词 ', h('b', { text: fmtCount(t.glossaryKeepOriginalHits) }))),
      kpi('自动兜底', bigNumber(fmtCount(t.failoverCount), '次'), t.failoverCount ? '已自动切换到备用通道' : '主通道全天稳定'),
    );
    renderSync(s);
    renderKeys(s);
  }

  return {
    el,
    update,
    repaint() {
      if (env.store.snapshot) renderSync(env.store.snapshot);
    },
    tick(now) {
      for (const n of coolNodes) {
        const c = n.card.circuit;
        if (c.state !== 'cooling') continue;
        const rem = remainingCooldown(c, env.store.snapshotAt, now);
        const key = n.card.providerId + n.card.slotLabel;
        n.num.replaceChildren(String(rem), h('small', { text: 's' }));
        n.fill.style.width = `${Math.min(100, (rem / Math.max(1, maxCool.get(key) ?? rem)) * 100)}%`;
        paintCooling(n.status, rem);
      }
    },
  };
}
