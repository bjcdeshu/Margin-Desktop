export const LANGS: ReadonlyArray<{ code: string; label: string }> = [
  { code: 'zh-CN', label: '简体中文' },
  { code: 'zh-TW', label: '繁體中文' },
  { code: 'en', label: '英文' },
  { code: 'ja', label: '日文' },
  { code: 'ko', label: '韩文' },
  { code: 'fr', label: '法文' },
  { code: 'de', label: '德文' },
  { code: 'es', label: '西班牙文' },
  { code: 'ru', label: '俄文' },
  { code: 'pt', label: '葡萄牙文' },
];

export function langLabel(code: string | null | undefined): string {
  if (!code || code === 'auto') return '自动检测';
  return LANGS.find((l) => l.code.toLowerCase() === code.toLowerCase())?.label ?? code;
}

export function targetLangLabel(code: string | null | undefined): string {
  return !code || code === 'auto' ? '自动 (中⇄英)' : langLabel(code);
}

export function languageOptions(which: 'source' | 'target') {
  return [
    { value: 'auto', label: which === 'source' ? langLabel('auto') : targetLangLabel('auto'), hint: 'auto' },
    ...LANGS.map(({ code, label }) => ({ value: code, label, hint: code })),
  ];
}

/** Display only. Match core's non-whitespace scalar count until the host resolves auto. */
export function inferAutoTargetLang(text: string): string {
  let total = 0;
  let han = 0;
  for (const char of text) {
    if (/[\u3040-\u30ff\uac00-\ud7af]/u.test(char)) return 'zh-CN';
    if (/\p{White_Space}/u.test(char)) continue;
    total++;
    if (/[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff]/u.test(char)) han++;
  }
  return total > 0 && han * 100 >= total * 15 ? 'en' : 'zh-CN';
}

/** `{ value, unit }` pair for sculpted numbers: 840 → 840ms, 1234 → 1.2s. */
export function splitMs(ms: number | null | undefined): { value: string; unit: string } | null {
  if (ms === null || ms === undefined || !Number.isFinite(ms)) return null;
  if (ms < 1000) return { value: String(Math.round(ms)), unit: 'ms' };
  return { value: (ms / 1000).toFixed(ms < 10_000 ? 1 : 0), unit: 's' };
}

export function fmtMs(ms: number | null | undefined): string {
  const s = splitMs(ms);
  return s ? `${s.value}${s.unit}` : '—';
}

export function fmtCount(n: number | null | undefined): string {
  if (n === null || n === undefined || !Number.isFinite(n)) return '—';
  return Math.round(n).toLocaleString('en-US');
}

export function fmtBytes(bytes: number | null | undefined): string {
  if (bytes === null || bytes === undefined || !Number.isFinite(bytes)) return '—';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
  return `${(bytes / 1024 / 1024 / 1024).toFixed(2)} GB`;
}

export function fmtMb(mb: number | null | undefined): string {
  if (mb === null || mb === undefined || !Number.isFinite(mb)) return '—';
  return `${mb.toFixed(1)} MB`;
}

export function fmtSecs(secs: number): string {
  if (secs < 60) return `${secs} 秒`;
  if (secs % 60 === 0) return `${secs / 60} 分钟`;
  return `${Math.floor(secs / 60)} 分 ${secs % 60} 秒`;
}

export function fmtRelative(iso: string | null | undefined, now = Date.now()): string | null {
  if (!iso) return null;
  const t = Date.parse(iso);
  if (!Number.isFinite(t)) return null;
  const diff = Math.max(0, now - t);
  const min = Math.floor(diff / 60_000);
  if (min < 1) return '刚刚';
  if (min < 60) return `${min} 分钟前`;
  const hr = Math.floor(min / 60);
  if (hr < 24) return `${hr} 小时前`;
  const day = Math.floor(hr / 24);
  if (day < 30) return `${day} 天前`;
  return new Date(t).toLocaleDateString('zh-CN');
}

export function pct(part: number, whole: number): string {
  if (!whole) return '—';
  return `${Math.round((part / whole) * 100)}%`;
}
