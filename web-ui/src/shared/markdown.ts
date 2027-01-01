/**
 * Safe streaming-tolerant Markdown renderer.
 *
 * Supported: paragraphs (soft line breaks), **bold** / __bold__, *em* / _em_,
 * `inline code`, - / * / + bullets, 1. ordered lists, > blockquotes,
 * ``` fenced code (unterminated fences render while streaming), # headings,
 * and --- rules. Links render as plain text (no navigation from model output).
 *
 * Output is built exclusively with createElement + createTextNode, so any
 * HTML in the source is shown literally and never parsed.
 */

type Block =
  | { kind: 'p'; lines: string[] }
  | { kind: 'h'; level: number; text: string }
  | { kind: 'code'; lang: string; text: string }
  | { kind: 'quote'; lines: string[] }
  | { kind: 'list'; ordered: boolean; start: number; items: string[] }
  | { kind: 'hr' };

const FENCE = /^\s{0,3}(`{3,}|~{3,})\s*([\w+-]*)\s*$/;
const BULLET = /^\s{0,3}[-*+]\s+(.*)$/;
const ORDERED = /^\s{0,3}(\d{1,9})[.)]\s+(.*)$/;
const QUOTE = /^\s{0,3}>\s?(.*)$/;
const HEADING = /^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$/;
const HR = /^\s{0,3}([-*_])(\s*\1){2,}\s*$/;

export function parseBlocks(src: string): Block[] {
  const lines = src.replace(/\r\n?/g, '\n').split('\n');
  const blocks: Block[] = [];
  let i = 0;

  const isBlockStart = (line: string): boolean =>
    FENCE.test(line) || BULLET.test(line) || ORDERED.test(line) || QUOTE.test(line) || HEADING.test(line) || HR.test(line);

  while (i < lines.length) {
    const line = lines[i] ?? '';

    if (!line.trim()) {
      i += 1;
      continue;
    }

    const fence = FENCE.exec(line);
    if (fence) {
      const marker = fence[1] ?? '```';
      const lang = fence[2] ?? '';
      const body: string[] = [];
      i += 1;
      while (i < lines.length) {
        const l = lines[i] ?? '';
        if (l.trim().startsWith(marker[0]!.repeat(marker.length)) && l.trim().replace(/[`~]/g, '') === '') {
          i += 1;
          break;
        }
        body.push(l);
        i += 1;
      }
      blocks.push({ kind: 'code', lang, text: body.join('\n') });
      continue;
    }

    if (HR.test(line)) {
      blocks.push({ kind: 'hr' });
      i += 1;
      continue;
    }

    const heading = HEADING.exec(line);
    if (heading) {
      blocks.push({ kind: 'h', level: (heading[1] ?? '#').length, text: heading[2] ?? '' });
      i += 1;
      continue;
    }

    if (QUOTE.test(line)) {
      const q: string[] = [];
      while (i < lines.length) {
        const m = QUOTE.exec(lines[i] ?? '');
        if (!m) break;
        q.push(m[1] ?? '');
        i += 1;
      }
      blocks.push({ kind: 'quote', lines: q });
      continue;
    }

    const bullet = BULLET.exec(line);
    const ordered = ORDERED.exec(line);
    if (bullet || ordered) {
      const isOrdered = !bullet;
      const items: string[] = [];
      const start = ordered ? Number(ordered[1]) : 1;
      while (i < lines.length) {
        const l = lines[i] ?? '';
        const m = isOrdered ? ORDERED.exec(l) : BULLET.exec(l);
        if (m) {
          items.push((isOrdered ? m[2] : m[1]) ?? '');
          i += 1;
          continue;
        }
        // lazy continuation line (indented, non-empty, not a new block)
        if (l.trim() && /^\s{2,}/.test(l) && !isBlockStart(l) && items.length) {
          items[items.length - 1] += '\n' + l.trim();
          i += 1;
          continue;
        }
        break;
      }
      blocks.push({ kind: 'list', ordered: isOrdered, start, items });
      continue;
    }

    const para: string[] = [];
    while (i < lines.length) {
      const l = lines[i] ?? '';
      if (!l.trim()) break;
      if (para.length && isBlockStart(l)) break;
      para.push(l.trim());
      i += 1;
    }
    blocks.push({ kind: 'p', lines: para });
  }
  return blocks;
}

/** Inline formatting → Nodes. Code spans win over emphasis. */
export function renderInline(text: string, doc: Document = document): Node[] {
  const out: Node[] = [];
  const codeRe = /(`+)([\s\S]*?[^`]|[^`])\1(?!`)/g;
  let last = 0;
  let m: RegExpExecArray | null;
  while ((m = codeRe.exec(text))) {
    if (m.index > last) out.push(...renderEmphasis(text.slice(last, m.index), doc));
    const code = doc.createElement('code');
    let inner = m[2] ?? '';
    if (/^ .* $/.test(inner) && inner.trim()) inner = inner.slice(1, -1);
    code.textContent = inner;
    out.push(code);
    last = m.index + m[0].length;
  }
  if (last < text.length) out.push(...renderEmphasis(text.slice(last), doc));
  return out;
}

function renderEmphasis(text: string, doc: Document): Node[] {
  const out: Node[] = [];
  const re = /(\*\*|__)(?=\S)([\s\S]*?\S)\1|(\*|_)(?=[^\s*_])([\s\S]*?[^\s*_])\3(?![\w*])|\[([^\]\n]+)\]\(([^)\s]+)\)/g;
  let last = 0;
  let m: RegExpExecArray | null;
  while ((m = re.exec(text))) {
    // Avoid intra-word underscores (snake_case) being treated as emphasis.
    if (m[3] === '_' && m.index > 0 && /\w/.test(text[m.index - 1] ?? '')) continue;
    if (m.index > last) pushText(out, text.slice(last, m.index), doc);
    if (m[1]) {
      const strong = doc.createElement('strong');
      strong.append(...renderEmphasis(m[2] ?? '', doc));
      out.push(strong);
    } else if (m[3]) {
      const em = doc.createElement('em');
      em.append(...renderEmphasis(m[4] ?? '', doc));
      out.push(em);
    } else {
      // Link: keep the label as text; never produce a navigable anchor.
      const span = doc.createElement('span');
      span.className = 'md-link';
      span.title = m[6] ?? '';
      span.textContent = m[5] ?? '';
      out.push(span);
    }
    last = m.index + m[0].length;
  }
  if (last < text.length) pushText(out, text.slice(last), doc);
  return out;
}

function pushText(out: Node[], text: string, doc: Document): void {
  // Soft line breaks inside a paragraph become <br>.
  const parts = text.split('\n');
  parts.forEach((part, idx) => {
    if (idx > 0) out.push(doc.createElement('br'));
    if (part) out.push(doc.createTextNode(part));
  });
}

export function renderMarkdown(src: string, doc: Document = document): DocumentFragment {
  const frag = doc.createDocumentFragment();
  for (const block of parseBlocks(src)) {
    switch (block.kind) {
      case 'p': {
        const p = doc.createElement('p');
        p.append(...renderInline(block.lines.join('\n'), doc));
        frag.appendChild(p);
        break;
      }
      case 'h': {
        const tag = block.level <= 2 ? 'h3' : 'h4';
        const el = doc.createElement(tag);
        el.append(...renderInline(block.text, doc));
        frag.appendChild(el);
        break;
      }
      case 'code': {
        const pre = doc.createElement('pre');
        const code = doc.createElement('code');
        if (block.lang) code.dataset.lang = block.lang;
        code.textContent = block.text;
        pre.appendChild(code);
        frag.appendChild(pre);
        break;
      }
      case 'quote': {
        const bq = doc.createElement('blockquote');
        bq.appendChild(renderMarkdown(block.lines.join('\n'), doc));
        frag.appendChild(bq);
        break;
      }
      case 'list': {
        const list = doc.createElement(block.ordered ? 'ol' : 'ul');
        if (block.ordered && block.start !== 1) list.setAttribute('start', String(block.start));
        for (const item of block.items) {
          const li = doc.createElement('li');
          li.append(...renderInline(item, doc));
          list.appendChild(li);
        }
        frag.appendChild(list);
        break;
      }
      case 'hr':
        frag.appendChild(doc.createElement('hr'));
        break;
    }
  }
  return frag;
}

export function renderMarkdownInto(el: Element, src: string): void {
  el.replaceChildren(renderMarkdown(src, el.ownerDocument));
}

/** Plain-text projection used for copy (keeps list markers, drops emphasis marks). */
export function markdownToPlain(src: string): string {
  return src
    .replace(/\r\n?/g, '\n')
    .replace(/^\s{0,3}(`{3,}|~{3,}).*$/gm, '')
    .replace(/(\*\*|__)(\S[\s\S]*?\S|\S)\1/g, '$2')
    .replace(/`([^`\n]+)`/g, '$1')
    .trim();
}
