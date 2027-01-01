import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import indexHtml from '../index.html?raw';
import pkg from '../package.json';

// TS via ?raw; CSS read from disk (Vitest's CSS pipeline blanks `?raw` stylesheets).
const tsSources = import.meta.glob<string>('../src/**/*.ts', { query: '?raw', import: 'default', eager: true });
const cssPaths = Object.keys(import.meta.glob('../src/**/*.css'));
const files = [
  ...Object.entries(tsSources).map(([path, text]) => ({ path, text })),
  ...cssPaths.map((path) => ({ path, text: readFileSync(new URL(path, import.meta.url), 'utf8') })),
  { path: 'index.html', text: indexHtml },
];

describe('static safety gates', () => {
  it('scans the whole source tree', () => {
    expect(files.length).toBeGreaterThan(15);
    expect(files.some((f) => f.path.endsWith('result.ts'))).toBe(true);
    expect(files.some((f) => f.path.endsWith('tokens.css'))).toBe(true);
  });

  it('no HTML-string sinks anywhere in the source', () => {
    const hits = files.filter((f) => /\.(innerHTML|outerHTML)\s*=|insertAdjacentHTML|document\.write\(/.test(f.text)).map((f) => f.path);
    expect(hits).toEqual([]);
  });

  it('no eval-like constructs', () => {
    const hits = files.filter((f) => /\beval\(|new Function\(/.test(f.text)).map((f) => f.path);
    expect(hits).toEqual([]);
  });

  it('no SimSun / banned terracotta tokens', () => {
    const hits = files.filter((f) => /SimSun|宋体|#C85A32|#DC8460/i.test(f.text)).map((f) => f.path);
    expect(hits).toEqual([]);
  });

  it('no private hostnames or local user paths leak into the source', () => {
    const banned = [/unbow\.de/i, /C:\\\\?Users\\\\?/i, /C:\/Users\//i];
    const hits = files.filter((f) => banned.some((re) => re.test(f.text))).map((f) => f.path);
    expect(hits).toEqual([]);
  });

  it('no external CDN or network fonts (SVG namespace excepted)', () => {
    const hits = files
      .flatMap((f) => (f.text.match(/https?:\/\/[^\s'"`)]+/g) ?? []).map((u) => `${f.path}: ${u}`))
      .filter((u) => !u.includes('http://www.w3.org/2000/svg'));
    expect(hits).toEqual([]);
  });

  it('every font stack ends in sans-serif or monospace (never a serif fallback)', () => {
    const decls = files.filter((f) => f.path.endsWith('.css')).flatMap((f) => f.text.match(/--font-[a-z]+:[^;]+;/g) ?? []);
    expect(decls.length).toBeGreaterThanOrEqual(4);
    expect(decls.filter((d) => !/(sans-serif|monospace);$/.test(d))).toEqual([]);
  });

  it('ships zero runtime dependencies', () => {
    expect(Object.keys((pkg as { dependencies?: Record<string, string> }).dependencies ?? {})).toEqual([]);
  });
});
