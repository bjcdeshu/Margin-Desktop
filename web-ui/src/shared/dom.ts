/**
 * Safe DOM construction. Every dynamic string becomes a Text node or an
 * attribute value set through setAttribute; `on*` attributes and script URLs
 * are rejected. No HTML string is ever parsed by this module.
 */

export type Child = Node | string | number | null | undefined | false;

type Listener<K extends keyof HTMLElementEventMap> = (ev: HTMLElementEventMap[K]) => void;

export interface Props {
  class?: string;
  text?: string;
  attrs?: Record<string, string | number | boolean | null | undefined>;
  data?: Record<string, string>;
  style?: Record<string, string>;
  on?: { [K in keyof HTMLElementEventMap]?: Listener<K> };
}

const UNSAFE_URL = /^\s*(javascript|vbscript|data:text\/html)/i;

export function setAttr(el: Element, name: string, value: string | number | boolean | null | undefined): void {
  const lower = name.toLowerCase();
  if (lower.startsWith('on')) throw new Error(`refusing inline event attribute: ${name}`);
  if (value === null || value === undefined || value === false) {
    el.removeAttribute(name);
    return;
  }
  const str = value === true ? '' : String(value);
  if ((lower === 'href' || lower === 'src' || lower === 'xlink:href' || lower === 'action') && UNSAFE_URL.test(str)) {
    throw new Error(`refusing unsafe URL in ${name}`);
  }
  el.setAttribute(name, str);
}

export function append(parent: Node, ...children: Child[]): void {
  for (const c of children) {
    if (c === null || c === undefined || c === false) continue;
    parent.appendChild(typeof c === 'string' || typeof c === 'number' ? document.createTextNode(String(c)) : c);
  }
}

export function h<K extends keyof HTMLElementTagNameMap>(
  tag: K,
  props?: Props | null,
  ...children: Child[]
): HTMLElementTagNameMap[K] {
  const el = document.createElement(tag);
  if (props) {
    if (props.class) el.className = props.class;
    if (props.text !== undefined) el.textContent = props.text;
    if (props.attrs) for (const [k, v] of Object.entries(props.attrs)) setAttr(el, k, v);
    if (props.data) for (const [k, v] of Object.entries(props.data)) el.dataset[k] = v;
    if (props.style) for (const [k, v] of Object.entries(props.style)) el.style.setProperty(k, v);
    if (props.on) {
      for (const [k, fn] of Object.entries(props.on)) {
        if (fn) el.addEventListener(k, fn as EventListener);
      }
    }
  }
  append(el, ...children);
  return el;
}

export function clear(el: Element): void {
  el.replaceChildren();
}

export function setText(el: Element, text: string): void {
  if (el.textContent !== text) el.textContent = text;
}

export function toggle(el: Element, cls: string, on: boolean): void {
  el.classList.toggle(cls, on);
}

export function show(el: HTMLElement, visible: boolean): void {
  el.hidden = !visible;
}

/** Coalesce bursts of cumulative updates; the renderer reads the latest state. */
export function coalesceFrame(render: () => void) {
  let frame: number | null = null;
  return {
    schedule() {
      if (frame !== null) return;
      frame = requestAnimationFrame(() => {
        frame = null;
        render();
      });
    },
    cancel() {
      if (frame !== null) cancelAnimationFrame(frame);
      frame = null;
    },
  };
}

/** Accept only inline raster images for thumbnails. */
export function safeImageSrc(url: string | null | undefined): string | null {
  if (!url) return null;
  if (/^data:image\/(png|jpe?g|webp|gif|bmp);base64,[a-z0-9+/=\s]+$/i.test(url)) return url;
  if (/^blob:/i.test(url)) return url;
  return null;
}

/** True when the focused element is an editable text field. */
export function isEditable(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  if (target.isContentEditable) return true;
  if (target instanceof HTMLTextAreaElement) return true;
  if (target instanceof HTMLInputElement) {
    return !['checkbox', 'radio', 'button', 'submit', 'range', 'color', 'file'].includes(target.type);
  }
  return false;
}

let uid = 0;
export function nextId(prefix = 'm'): string {
  uid += 1;
  return `${prefix}-${uid}`;
}
