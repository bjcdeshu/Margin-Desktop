import type { HostToWebMessage, HotkeySettings, StudioSnapshotMsg, UiColorMode } from '../../shared/contract';
import { accel, createSwitch, toast, type Switch } from '../../shared/controls';
import { h, setText } from '../../shared/dom';
import { fmtSecs } from '../../shared/format';
import { createSeg, type Seg } from '../../shared/seg';
import type { Panel, StudioEnv } from './types';

const HOTKEYS: ReadonlyArray<{ key: keyof HotkeySettings; label: string }> = [
  { key: 'regionTranslate', label: '屏幕框选直译' },
  { key: 'directSelection', label: '划词直译' },
  { key: 'quickWindow', label: '快捷双栏' },
  { key: 'inputQuickTranslate', label: '输入框快捷译写' },
];

type BoolPref = 'browserAutoYield' | 'suppressTripleSpaceInSensitiveApps' | 'smartClipboardEnabled' | 'autoVisionOnEmptyOcr' | 'startWithWindows';

const TOGGLES: ReadonlyArray<{ key: BoolPref; label: string; sub: string }> = [
  { key: 'browserAutoYield', label: '浏览器前台自动礼让', sub: '浏览器在前台时由 Margin 扩展处理' },
  { key: 'suppressTripleSpaceInSensitiveApps', label: '终端与密码框安全跳过', sub: '终端、密码框与远程会话中不触发三击空格' },
  { key: 'smartClipboardEnabled', label: '剪贴板自动识别', sub: '打开快捷双栏时自动带入剪贴板里的文字或截图' },
  { key: 'autoVisionOnEmptyOcr', label: 'OCR 为空自动视觉精翻', sub: '默认关闭 · 开启后将识别失败的截图上传至视觉模型' },
  { key: 'startWithWindows', label: '开机自动启动', sub: '登录 Windows 后常驻托盘，空载仅占约 16 MB 内存' },
];

const OCR_CHOICES = [60, 120, 240, 600];
const WEBVIEW_CHOICES = [60, 180, 300, 600];

/** Normalise a keydown into an accelerator string like "Ctrl+Alt+T". */
export function acceleratorFromEvent(e: Pick<KeyboardEvent, 'key' | 'code' | 'ctrlKey' | 'altKey' | 'shiftKey' | 'metaKey'>): string | null {
  const mods: string[] = [];
  if (e.ctrlKey) mods.push('Ctrl');
  if (e.altKey) mods.push('Alt');
  if (e.shiftKey) mods.push('Shift');
  if (e.metaKey) mods.push('Win');
  if (['Control', 'Alt', 'Shift', 'Meta', 'OS', 'AltGraph'].includes(e.key)) return null;
  let key: string;
  if (/^Key[A-Z]$/.test(e.code)) key = e.code.slice(3);
  else if (/^Digit\d$/.test(e.code)) key = e.code.slice(5);
  else if (/^F\d{1,2}$/.test(e.key)) key = e.key;
  else if (e.key === ' ' || e.code === 'Space') key = 'Space';
  else if (e.key.length === 1) key = e.key.toUpperCase();
  else key = e.key;
  if (!mods.length && !/^F\d{1,2}$/.test(key)) return null; // global hotkeys need a modifier
  return [...mods, key].join('+');
}

function choiceSeg(values: number[], current: number, label: string, onChange: (v: number) => void): Seg<string> {
  const all = values.includes(current) ? values : [...values, current].sort((a, b) => a - b);
  return createSeg({
    options: all.map((v) => ({ value: String(v), label: fmtSecs(v).replace(' 分钟', ' 分').replace(' 秒', ' 秒') })),
    value: String(current),
    ariaLabel: label,
    size: 'sm',
    onChange: (v) => onChange(Number(v)),
  });
}

export function createPrefsPanel(env: StudioEnv): Panel {
  let hotkeys: HotkeySettings | null = null;
  let capturing: keyof HotkeySettings | null = null;
  const hotkeyList = h('div', { class: 'keys-edit' });
  const switches = new Map<BoolPref, Switch>();
  const toggleRows = TOGGLES.map((t) => {
    const sw = createSwitch({ value: false, ariaLabel: t.label, onChange: (on) => env.send({ type: 'updateSettings', patch: { [t.key]: on } }) });
    switches.set(t.key, sw);
    return h('div', { class: 'pref-row' }, h('div', { class: 'pref-l' }, h('span', { class: 'nm', text: t.label }), h('span', { class: 'sub', text: t.sub })), sw.el);
  });

  const selectionSeg = createSeg<'icon' | 'instant' | 'off'>({
    options: [
      { value: 'icon', label: '小浮条' },
      { value: 'instant', label: '划完直译' },
      { value: 'off', label: '关闭' },
    ],
    value: 'icon',
    ariaLabel: '桌面划词触发',
    size: 'sm',
    onChange: (triggerMode) => env.send({ type: 'updateSettings', patch: { selection: { enabled: triggerMode !== 'off', triggerMode } } }),
  });
  const selectionRow = h(
    'div',
    { class: 'pref-row selection-pref' },
    h('span', { class: 'nm', text: '桌面划词触发' }),
    selectionSeg.el,
    h('span', { class: 'sub', text: '选中桌面文字后弹出小浮条或直接翻译（与浏览器扩展独立）' }),
  );

  const themeSeg = createSeg<UiColorMode>({
    options: [
      { value: 'system', label: '跟随系统', icon: 'monitor' },
      { value: 'paper', label: '浅色', icon: 'sun' },
      { value: 'night', label: '深色', icon: 'moon' },
    ],
    value: 'system',
    ariaLabel: '主题模式',
    onChange: (mode) => env.send({ type: 'updateSettings', patch: { uiColorMode: mode } }),
  });
  const ocrSlot = h('div', { class: 'seg-slot' });
  const webSlot = h('div', { class: 'seg-slot' });
  let ocrKey = '';
  let webKey = '';

  const guide = h('textarea', {
    class: 'field guide',
    attrs: { rows: 4, spellcheck: 'false', placeholder: '例如：技术文档保留英文术语；语气简洁，不使用“您”。', 'aria-label': '自定义风格指南', maxlength: 2000 },
  });
  const guideNote = h('span', { class: 'sub' });
  let guideDirty = false;
  const guideSave = h('button', {
    class: 'btn-primary sm',
    attrs: { type: 'button', disabled: true },
    text: '保存',
    on: {
      click: () => {
        env.send({ type: 'updateSettings', patch: { desktopStyleGuide: guide.value.trim() } });
        guideDirty = false;
        guideSave.disabled = true;
        toast('ok', guide.value.trim() ? '风格指南已保存' : '已清空桌面风格指南');
      },
    },
  });
  guide.addEventListener('input', () => {
    guideDirty = true;
    guideSave.disabled = false;
  });

  const el = h(
    'div',
    { class: 'panel', data: { panel: 'keys' } },
    h('div', { class: 'st-head' }, h('div', null, h('div', { class: 'st-eyebrow', text: '输入' }), h('h2', { text: '快捷键与边界' }))),
    h(
      'div',
      { class: 'prefs-grid' },
      h(
        'div',
        { class: 'col' },
        h('div', { class: 'st-label', text: '全局快捷键' }),
        h('div', { class: 'bento' }, hotkeyList),
        h('div', { class: 'st-label', text: '外观' }),
        h('div', { class: 'bento' }, h('div', { class: 'pref-row' }, h('div', { class: 'pref-l' }, h('span', { class: 'nm', text: '主题模式' }), h('span', { class: 'sub', text: '深色适配 WOLED' })), themeSeg.el)),
        h('div', { class: 'st-label', text: '资源回收' }),
        h(
          'div',
          { class: 'bento' },
          h('div', { class: 'pref-row stack' }, h('div', { class: 'pref-l' }, h('span', { class: 'nm', text: 'OCR 空闲卸载' }), h('span', { class: 'sub', text: '释放 PP-OCRv6 内存' })), ocrSlot),
          h('div', { class: 'pref-row stack' }, h('div', { class: 'pref-l' }, h('span', { class: 'nm', text: '窗口空闲回收' }), h('span', { class: 'sub', text: '释放隐藏窗口的 WebView2' })), webSlot),
        ),
      ),
      h(
        'div',
        { class: 'col' },
        h('div', { class: 'st-label', text: '智能边界' }),
        h('div', { class: 'bento' }, selectionRow, ...toggleRows),
        h('div', { class: 'st-label', text: '自定义风格指南' }),
        h('div', { class: 'bento guide-card' }, guide, h('div', { class: 'guide-foot' }, guideNote, h('span', { class: 'flex' }), guideSave)),
      ),
    ),
  );

  function renderHotkeys(): void {
    if (!hotkeys) return;
    const hk = hotkeys;
    hotkeyList.replaceChildren(
      ...HOTKEYS.map((item) => {
        const active = capturing === item.key;
        return h(
          'div',
          { class: `key-row edit${active ? ' capturing' : ''}` },
          h('span', { class: 'key-label', text: item.label }),
          h('span', { class: 'flex' }),
          active ? h('span', { class: 'capture-hint', text: '请按下新组合键 · Esc 取消' }) : accel(hk[item.key]),
          h('button', {
            class: 'ghost-btn',
            attrs: { type: 'button' },
            text: active ? '取消' : '修改',
            on: {
              click: () => {
                capturing = active ? null : item.key;
                renderHotkeys();
              },
            },
          }),
        );
      }),
      h('div', { class: 'key-row edit static' }, h('span', { class: 'key-label', text: '输入框内译写' }), h('span', { class: 'flex' }), h('span', { class: 'kbd-group' }, h('kbd', { text: 'Space' }), h('span', { class: 'x', text: '×3' }))),
    );
  }

  const onKey = (e: KeyboardEvent): void => {
    if (!capturing || !hotkeys) return;
    e.preventDefault();
    e.stopPropagation();
    if (e.key === 'Escape') {
      capturing = null;
      renderHotkeys();
      return;
    }
    const combo = acceleratorFromEvent(e);
    if (!combo) return;
    const clash = HOTKEYS.find((k) => k.key !== capturing && hotkeys![k.key].toLowerCase() === combo.toLowerCase());
    if (clash) {
      toast('warn', `${combo} 已用于「${clash.label}」`);
      return;
    }
    hotkeys = { ...hotkeys, [capturing]: combo };
    capturing = null;
    env.send({ type: 'updateSettings', patch: { hotkeys } });
    renderHotkeys();
  };
  document.addEventListener('keydown', onKey, true);

  function update(s: StudioSnapshotMsg): void {
    if (!capturing) {
      hotkeys = { ...s.desktop.hotkeys };
      renderHotkeys();
    }
    for (const t of TOGGLES) switches.get(t.key)?.set(!!s.desktop[t.key]);
    const { enabled, triggerMode } = s.selection;
    selectionSeg.set(!enabled || triggerMode === 'off' ? 'off' : triggerMode === 'instant' ? 'instant' : 'icon', { silent: true });
    themeSeg.set(s.uiColorMode, { silent: true });

    const ok = String(s.desktop.ocrIdleUnloadSecs);
    if (ok !== ocrKey) {
      ocrKey = ok;
      const seg = choiceSeg(OCR_CHOICES, s.desktop.ocrIdleUnloadSecs, 'OCR 空闲卸载', (v) => env.send({ type: 'updateSettings', patch: { ocrIdleUnloadSecs: v } }));
      ocrSlot.replaceChildren(seg.el);
    }
    const wk = String(s.desktop.webviewIdleDisposeSecs);
    if (wk !== webKey) {
      webKey = wk;
      const seg = choiceSeg(WEBVIEW_CHOICES, s.desktop.webviewIdleDisposeSecs, '窗口空闲回收', (v) => env.send({ type: 'updateSettings', patch: { webviewIdleDisposeSecs: v } }));
      webSlot.replaceChildren(seg.el);
    }
    if (!guideDirty && document.activeElement !== guide) guide.value = s.desktop.desktopStyleGuide ?? '';
    setText(guideNote, s.desktop.inheritWebStyleGuide ? '继承浏览器风格指南 · 此处优先' : '仅使用此处的桌面风格指南');
  }

  return {
    el,
    update,
    handle(msg: HostToWebMessage) {
      if (msg.type === 'themeChanged') themeSeg.set(msg.mode, { silent: true });
    },
    onShow() {
      selectionSeg.refresh();
      themeSeg.refresh();
    },
  };
}
