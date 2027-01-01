import { describe, expect, it } from 'vitest';
import { markdownToPlain, parseBlocks, renderMarkdown } from '../src/shared/markdown';

const render = (src: string): HTMLDivElement => {
  const div = document.createElement('div');
  div.appendChild(renderMarkdown(src));
  return div;
};

describe('safe markdown renderer', () => {
  it('never parses HTML: <script> stays literal text', () => {
    const el = render('<script>alert(1)</script> hello');
    expect(el.querySelector('script')).toBeNull();
    expect(el.textContent).toContain('<script>alert(1)</script>');
  });

  it('never creates <img onerror> from model output', () => {
    const el = render('Look: <img src=x onerror="alert(1)"> **bold**');
    expect(el.querySelector('img')).toBeNull();
    expect(el.querySelectorAll('[onerror]').length).toBe(0);
    expect(el.textContent).toContain('<img src=x onerror="alert(1)">');
    expect(el.querySelector('strong')?.textContent).toBe('bold');
  });

  it('keeps HTML inside code spans and fences literal', () => {
    const el = render('`<b>x</b>`\n\n```html\n<iframe src="javascript:alert(1)"></iframe>\n```');
    expect(el.querySelector('b')).toBeNull();
    expect(el.querySelector('iframe')).toBeNull();
    expect(el.querySelector('p code')?.textContent).toBe('<b>x</b>');
    expect(el.querySelector('pre code')?.textContent).toContain('<iframe');
    expect((el.querySelector('pre code') as HTMLElement).dataset.lang).toBe('html');
  });

  it('renders links as inert text (no anchors, no javascript: URLs)', () => {
    const el = render('[click](javascript:alert(1)) and [site](https://example.com)');
    expect(el.querySelector('a')).toBeNull();
    expect(el.textContent).toContain('click');
    expect(el.querySelector('.md-link')).not.toBeNull();
  });

  it('renders bold, emphasis and inline code', () => {
    const el = render('**KV Cache** 量化保持 *精度*，见 `Transformer`。');
    expect(el.querySelector('strong')?.textContent).toBe('KV Cache');
    expect(el.querySelector('em')?.textContent).toBe('精度');
    expect(el.querySelector('code')?.textContent).toBe('Transformer');
  });

  it('does not treat snake_case or ** inside code as formatting', () => {
    const el = render('use `a**b**c` and some_var_name here');
    expect(el.querySelector('strong')).toBeNull();
    expect(el.querySelector('em')).toBeNull();
    expect(el.textContent).toContain('some_var_name');
  });

  it('renders bullet and ordered lists', () => {
    const el = render('- 适用场景：长上下文\n- 术语保护：`KV Cache`\n\n1. first\n2. second');
    const ul = el.querySelector('ul')!;
    expect(ul.children).toHaveLength(2);
    expect(ul.querySelector('code')?.textContent).toBe('KV Cache');
    const ol = el.querySelector('ol')!;
    expect(ol.children).toHaveLength(2);
    expect(ol.children[1]?.textContent).toBe('second');
  });

  it('renders blockquotes with nested inline formatting', () => {
    const el = render('> **注意**：保留原词\n> 第二行');
    const bq = el.querySelector('blockquote')!;
    expect(bq).not.toBeNull();
    expect(bq.querySelector('strong')?.textContent).toBe('注意');
    expect(bq.querySelector('br')).not.toBeNull();
  });

  it('splits paragraphs on blank lines and keeps soft breaks', () => {
    const el = render('第一段\n同段换行\n\n第二段');
    const ps = el.querySelectorAll('p');
    expect(ps).toHaveLength(2);
    expect(ps[0]?.querySelector('br')).not.toBeNull();
  });

  it('tolerates an unterminated fence while streaming', () => {
    const blocks = parseBlocks('intro\n\n```ts\nconst a = 1;');
    expect(blocks.at(-1)).toEqual({ kind: 'code', lang: 'ts', text: 'const a = 1;' });
  });

  it('renders headings and rules', () => {
    const el = render('## 标题\n\n---\n\n正文');
    expect(el.querySelector('h3')?.textContent).toBe('标题');
    expect(el.querySelector('hr')).not.toBeNull();
  });

  it('markdownToPlain strips emphasis markers for clipboard', () => {
    expect(markdownToPlain('**KV Cache** 与 `Transformer`')).toBe('KV Cache 与 Transformer');
  });
});
