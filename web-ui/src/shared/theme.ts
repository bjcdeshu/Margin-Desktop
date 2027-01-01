import type { UiColorMode } from './contract';

export type ThemeName = 'dark' | 'light';

export function applyTheme(theme: ThemeName, root: HTMLElement = document.documentElement, opts: { animate?: boolean } = {}): void {
  if (root.dataset.theme === theme && root.style.colorScheme === theme) return;
  const apply = (): void => {
    root.dataset.theme = theme;
    root.style.colorScheme = theme;
  };
  const doc = root.ownerDocument as Document & { startViewTransition?: (cb: () => void) => unknown };
  const reduce = typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
  if (opts.animate && doc.startViewTransition && !reduce && doc.visibilityState === 'visible') doc.startViewTransition(apply);
  else apply();
}

export function systemPrefersDark(): boolean {
  return typeof matchMedia !== 'function' || matchMedia('(prefers-color-scheme: dark)').matches;
}

export function themeForMode(mode: UiColorMode): ThemeName {
  if (mode === 'paper') return 'light';
  if (mode === 'night') return 'dark';
  return systemPrefersDark() ? 'dark' : 'light';
}

export function parseThemeParam(value: string | null): ThemeName | null {
  if (value === 'dark' || value === 'night') return 'dark';
  if (value === 'light' || value === 'paper') return 'light';
  return null;
}
