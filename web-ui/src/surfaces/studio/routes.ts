import type { CircuitStateView, HostToWebMessage, RedactedProviderView, SceneRoutingConfig, StudioSnapshotMsg, ThinkingPolicy } from '../../shared/contract';
import { createSwitch } from '../../shared/controls';
import { h } from '../../shared/dom';
import { fmtMs } from '../../shared/format';
import { icon } from '../../shared/icons';
import { createSelect, isMenuOpen, type MenuItem } from '../../shared/menu';
import { remainingCooldown, type Panel, type StudioEnv } from './types';

const SCENES: ReadonlyArray<{ key: keyof SceneRoutingConfig; label: string; hint: string }> = [
  { key: 'webpage', label: '网页与快捷双栏', hint: '快捷双栏、启动器与默认通道' },
  { key: 'selection', label: '划词 / 框选', hint: '划词直译与屏幕框选 OCR' },
  { key: 'input', label: '输入译写', hint: '输入框三击空格与 Alt+I' },
  { key: 'image', label: '视觉精翻', hint: '截图直接交给视觉模型' },
];

const THINKING: ReadonlyArray<MenuItem<string>> = [
  { value: 'low', label: '低思考 · 最快' },
  { value: 'provider-default', label: '跟随模型默认' },
  { value: 'disabled', label: '关闭思考' },
];

export function thinkingKey(p: ThinkingPolicy): string {
  return p.mode;
}

function circuitBadge(c: CircuitStateView, snapshotAt: number): HTMLElement {
  if (c.state === 'cooling') {
    const rem = remainingCooldown(c, snapshotAt, Date.now());
    return h('span', { class: 'status warn', attrs: { title: c.reason } }, h('i', { class: 'dot warn' }), rem > 0 ? `冷却中 · ${rem}s` : '半开探测中');
  }
  if (c.state === 'half-open') return h('span', { class: 'status warn' }, h('i', { class: 'dot warn' }), '探测中');
  return h('span', { class: 'status ok' }, h('i', { class: 'dot ok' }), '可用');
}

export function createRoutesPanel(env: StudioEnv): Panel {
  const routingCard = h('div', { class: 'bento rows' });
  const providerList = h('div', { class: 'prov-list' });
  const summary = h('div', { class: 'st-pills' });
  const tests = new Map<string, { state: 'running' | 'ok' | 'fail'; text: string }>();
  let lastKey = '';
  let deferred: StudioSnapshotMsg | null = null;

  const el = h(
    'div',
    { class: 'panel', data: { panel: 'route' } },
    h('div', { class: 'st-head' }, h('div', null, h('div', { class: 'st-eyebrow', text: '路由' }), h('h2', { text: '通道与熔断' })), summary),
    h('div', { class: 'st-label' }, '场景路由', h('span', { class: 'aside', text: '修改即时生效 · 主通道失败自动切到兜底' })),
    routingCard,
    h('div', { class: 'st-label' }, '通道', h('span', { class: 'aside', text: '仅显示脱敏密钥 · 原始密钥从不离开本机加密区' })),
    providerList,
  );

  function providerItems(providers: RedactedProviderView[], extra: MenuItem<string>[]): MenuItem<string>[] {
    return extra.concat(providers.map((p) => ({ value: p.id, label: p.name || p.id, hint: p.model })));
  }

  function renderRouting(s: StudioSnapshotMsg): void {
    const rows = SCENES.map((scene) => {
      const current = s.routing[scene.key];
      const base: MenuItem<string>[] = scene.key === 'webpage' ? [] : [{ value: 'inherit', label: '跟随网页通道' }];
      const items = providerItems(s.providers, base);
      if (scene.key === 'webpage' && !items.some((i) => i.value === 'google-free')) items.push({ value: 'google-free', label: 'Google 免费翻译', hint: '无需密钥' });
      if (!items.some((i) => i.value === current)) items.push({ value: current, label: current, hint: '未知通道' });
      const select = createSelect({
        items,
        value: current,
        ariaLabel: `${scene.label} 通道`,
        class: 'route-select',
        onChange: (value) => {
          const routing: SceneRoutingConfig = { ...s.routing, [scene.key]: value };
          s.routing = routing;
          env.send({ type: 'updateSettings', patch: { routing } });
        },
      });
      return h('div', { class: 'rrow' }, h('div', { class: 'rrow-l' }, h('span', { class: 'nm', text: scene.label }), h('span', { class: 'sub', text: scene.hint })), select.el);
    });
    routingCard.replaceChildren(...rows);
  }

  function providerRow(p: RedactedProviderView, s: StudioSnapshotMsg): HTMLElement {
    const enable = createSwitch({
      value: p.enabled,
      ariaLabel: `启用 ${p.name}`,
      onChange: (on) =>
        env.send({ type: 'updateProviderFallback', providerId: p.id, fallbackProviderId: p.fallbackProviderId, thinkingPolicy: null, enabled: on }),
    });
    const others = s.providers.filter((o) => o.id !== p.id);
    const fallbackItems: MenuItem<string>[] = [{ value: '', label: '不兜底' }, ...others.map((o) => ({ value: o.id, label: o.name || o.id, hint: o.model }))];
    const fb = createSelect({
      items: fallbackItems,
      value: p.fallbackProviderId ?? '',
      ariaLabel: `${p.name} 兜底通道`,
      onChange: (v) => {
        p.fallbackProviderId = v || null;
        env.send({ type: 'updateProviderFallback', providerId: p.id, fallbackProviderId: v || null, thinkingPolicy: null, enabled: null });
      },
    });
    const tItems = [...THINKING];
    if (p.thinkingPolicy.mode === 'enabled') {
      const budget = p.thinkingPolicy.budgetTokens;
      tItems.push({ value: 'enabled', label: budget ? `开启 · 预算 ${budget}` : '开启思考', disabled: true });
    }
    const think = createSelect({
      items: tItems,
      value: thinkingKey(p.thinkingPolicy),
      ariaLabel: `${p.name} 思考策略`,
      onChange: (v) => {
        const policy = { mode: v } as ThinkingPolicy;
        p.thinkingPolicy = policy;
        env.send({ type: 'updateProviderFallback', providerId: p.id, fallbackProviderId: p.fallbackProviderId, thinkingPolicy: policy, enabled: null });
      },
    });
    const test = tests.get(p.id);
    const testOut = h('span', { class: `test-out ${test?.state ?? ''}`, text: test?.text ?? '' });
    const testBtn = h(
      'button',
      {
        class: 'ghost-btn',
        attrs: { type: 'button', disabled: test?.state === 'running' },
        on: {
          click: () => {
            tests.set(p.id, { state: 'running', text: '测试中…' });
            testOut.className = 'test-out running';
            testOut.textContent = '测试中…';
            testBtn.disabled = true;
            env.send({ type: 'testProvider', providerId: p.id });
          },
        },
      },
      icon('zap', 'ic sm'),
      h('span', { text: '测试连通' }),
    );
    const keyText = p.keyCount > 1 ? `${p.maskedKey} ×${p.keyCount}` : p.maskedKey || '未配置密钥';

    return h(
      'div',
      { class: `bento prov${p.enabled ? '' : ' off'}`, data: { provider: p.id } },
      h(
        'div',
        { class: 'prov-top' },
        h('span', { class: 'prov-name', text: p.name || p.id }),
        h('span', { class: 'mtag', text: p.preset }),
        p.supportsVision ? h('span', { class: 'mtag vis' }, icon('eye', 'ic xs'), '视觉') : null,
        circuitBadge(p.circuit, env.store.snapshotAt),
        h('span', { class: 'flex' }),
        enable.el,
      ),
      h(
        'div',
        { class: 'prov-meta' },
        h('span', { class: 'mono', text: p.baseUrlDisplay }),
        h('span', { class: 'sep', text: '·' }),
        h('span', { class: 'mono strong', text: p.model }),
        h('span', { class: 'sep', text: '·' }),
        h('span', { class: 'mono key', attrs: { title: '脱敏显示' }, text: keyText }),
      ),
      h(
        'div',
        { class: 'prov-ctl' },
        h('label', { class: 'ctl' }, h('span', { text: '兜底' }), fb.el),
        h('label', { class: 'ctl' }, h('span', { text: '思考' }), think.el),
        h('span', { class: 'flex' }),
        testOut,
        testBtn,
      ),
    );
  }

  function render(s: StudioSnapshotMsg): void {
    const cooling = s.providers.filter((p) => p.circuit.state !== 'closed').length;
    const enabled = s.providers.filter((p) => p.enabled).length;
    summary.replaceChildren(h('span', { class: 'pill' }, h('i', { class: 'dot ok' }), `${enabled} 条通道启用`));
    if (cooling) summary.append(h('span', { class: 'pill' }, h('i', { class: 'dot warn' }), `${cooling} 条冷却或探测中`));
    renderRouting(s);
    providerList.replaceChildren(
      ...(s.providers.length
        ? s.providers.map((p) => providerRow(p, s))
        : [h('div', { class: 'bento empty-card' }, h('span', { text: '还没有通道 · 从浏览器扩展同步最省事' }), h('button', { class: 'link', attrs: { type: 'button' }, on: { click: () => env.goto('sync') } }, '去同步', icon('arrow', 'ic sm')))]),
    );
  }

  function update(s: StudioSnapshotMsg): void {
    const key = JSON.stringify([s.providers, s.routing]);
    if (key === lastKey) return;
    if (isMenuOpen()) {
      deferred = s; // don't yank a menu out from under the user
      return;
    }
    lastKey = key;
    render(s);
  }

  return {
    el,
    update,
    handle(msg: HostToWebMessage) {
      if (msg.type !== 'providerTestResult') return;
      const res = { state: msg.ok ? ('ok' as const) : ('fail' as const), text: msg.ok ? `连通 · ${fmtMs(msg.latencyMs)}` : msg.message || '连接失败' };
      tests.set(msg.providerId, res);
      const row = Array.from(providerList.querySelectorAll<HTMLElement>('[data-provider]')).find((r) => r.dataset.provider === msg.providerId);
      const out = row?.querySelector<HTMLElement>('.test-out');
      const btn = row?.querySelector<HTMLButtonElement>('.prov-ctl .ghost-btn');
      if (out) {
        out.className = `test-out ${res.state}`;
        out.textContent = res.text;
        out.title = msg.message;
      }
      if (btn) btn.disabled = false;
    },
    tick() {
      if (deferred && !isMenuOpen()) {
        const s = deferred;
        deferred = null;
        update(s);
      }
    },
  };
}
