/**
 * Static icon set (24px grid, 1.8 stroke). Built with createElementNS from
 * trusted constant geometry only; no markup strings, no interpolation.
 */

type Shape =
  | ['path', string]
  | ['circle', number, number, number]
  | ['rect', number, number, number, number, number];

const ICONS = {
  translate: [['path', 'm5 8 6 6'], ['path', 'm4 14 6-6 2-3'], ['path', 'M2 5h12'], ['path', 'M7 2h1'], ['path', 'm22 22-5-10-5 10'], ['path', 'M14 18h6']],
  scan: [['path', 'M3 7V5a2 2 0 0 1 2-2h2'], ['path', 'M17 3h2a2 2 0 0 1 2 2v2'], ['path', 'M21 17v2a2 2 0 0 1-2 2h-2'], ['path', 'M7 21H5a2 2 0 0 1-2-2v-2'], ['path', 'M7 12h10']],
  bulb: [['path', 'M15 14c.2-1 .7-1.7 1.5-2.5 1-.9 1.5-2.2 1.5-3.5A6 6 0 0 0 6 8c0 1 .2 2.2 1.5 3.5.7.7 1.3 1.5 1.5 2.5'], ['path', 'M9 18h6'], ['path', 'M10 22h4']],
  summary: [['path', 'M21 6H3'], ['path', 'M15 12H3'], ['path', 'M17 18H3']],
  pin: [['path', 'M12 17v5'], ['path', 'M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z']],
  x: [['path', 'M18 6 6 18'], ['path', 'm6 6 12 12']],
  minus: [['path', 'M5 12h14']],
  plus: [['path', 'M12 5v14'], ['path', 'M5 12h14']],
  chev: [['path', 'm6 9 6 6 6-6']],
  copy: [['rect', 8, 8, 14, 14, 2], ['path', 'M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2']],
  check: [['path', 'M20 6 9 17l-5-5']],
  retry: [['path', 'M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8'], ['path', 'M3 3v5h5']],
  eye: [['path', 'M2.06 12.35a1 1 0 0 1 0-.7 10.75 10.75 0 0 1 19.88 0 1 1 0 0 1 0 .7 10.75 10.75 0 0 1-19.88 0'], ['circle', 12, 12, 3]],
  swap: [['path', 'M8 3 4 7l4 4'], ['path', 'M4 7h16'], ['path', 'm16 21 4-4-4-4'], ['path', 'M20 17H4']],
  grid: [['rect', 3, 3, 7, 7, 1.5], ['rect', 14, 3, 7, 7, 1.5], ['rect', 14, 14, 7, 7, 1.5], ['rect', 3, 14, 7, 7, 1.5]],
  activity: [['path', 'M22 12h-2.48a2 2 0 0 0-1.93 1.46l-2.35 8.36a.25.25 0 0 1-.48 0L9.24 2.18a.25.25 0 0 0-.48 0l-2.35 8.36A2 2 0 0 1 4.49 12H2']],
  keyboard: [['path', 'M10 8h.01'], ['path', 'M12 12h.01'], ['path', 'M14 8h.01'], ['path', 'M16 12h.01'], ['path', 'M18 8h.01'], ['path', 'M6 8h.01'], ['path', 'M7 16h10'], ['path', 'M8 12h.01'], ['rect', 2, 4, 20, 16, 2]],
  book: [['path', 'M12 7v14'], ['path', 'M3 18a1 1 0 0 1-1-1V4a1 1 0 0 1 1-1h5a4 4 0 0 1 4 4 4 4 0 0 1 4-4h5a1 1 0 0 1 1 1v13a1 1 0 0 1-1 1h-6a3 3 0 0 0-3 3 3 3 0 0 0-3-3z']],
  sync: [['path', 'M3 12a9 9 0 0 1 9-9 9.75 9.75 0 0 1 6.74 2.74L21 8'], ['path', 'M21 3v5h-5'], ['path', 'M21 12a9 9 0 0 1-9 9 9.75 9.75 0 0 1-6.74-2.74L3 16'], ['path', 'M8 16H3v5']],
  shield: [['path', 'M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z'], ['path', 'm9 12 2 2 4-4']],
  chrome: [['circle', 12, 12, 10], ['circle', 12, 12, 4], ['path', 'M21.17 8H12'], ['path', 'M3.95 6.06 8.54 14'], ['path', 'M10.88 21.94 15.46 14']],
  arrow: [['path', 'M5 12h14'], ['path', 'm12 5 7 7-7 7']],
  moon: [['path', 'M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z']],
  sun: [['circle', 12, 12, 4], ['path', 'M12 2v2'], ['path', 'M12 20v2'], ['path', 'm4.93 4.93 1.41 1.41'], ['path', 'm17.66 17.66 1.41 1.41'], ['path', 'M2 12h2'], ['path', 'M20 12h2'], ['path', 'm6.34 17.66-1.41 1.41'], ['path', 'm19.07 4.93-1.41 1.41']],
  monitor: [['rect', 2, 3, 20, 14, 2], ['path', 'M8 21h8'], ['path', 'M12 17v4']],
  image: [['rect', 3, 3, 18, 18, 2], ['circle', 9, 9, 2], ['path', 'm21 15-3.09-3.09a2 2 0 0 0-2.82 0L6 21']],
  file: [['path', 'M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z'], ['path', 'M14 2v4a2 2 0 0 0 2 2h4']],
  clipboard: [['rect', 8, 2, 8, 4, 1], ['path', 'M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2']],
  search: [['circle', 11, 11, 8], ['path', 'm21 21-4.3-4.3']],
  trash: [['path', 'M3 6h18'], ['path', 'M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6'], ['path', 'M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2']],
  alert: [['path', 'm21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3'], ['path', 'M12 9v4'], ['path', 'M12 17h.01']],
  zap: [['path', 'M4 14a1 1 0 0 1-.78-1.63l9.9-10.2a.5.5 0 0 1 .86.46l-1.92 6.02A1 1 0 0 0 13 10h7a1 1 0 0 1 .78 1.63l-9.9 10.2a.5.5 0 0 1-.86-.46l1.92-6.02A1 1 0 0 0 11 14z']],
  stop: [['rect', 6, 6, 12, 12, 2]],
  pause: [['rect', 6, 5, 4, 14, 1], ['rect', 14, 5, 4, 14, 1]],
} satisfies Record<string, Shape[]>;

export type IconName = keyof typeof ICONS;

const NS = 'http://www.w3.org/2000/svg';

export function icon(name: IconName, cls = 'ic'): SVGSVGElement {
  const svg = document.createElementNS(NS, 'svg');
  svg.setAttribute('viewBox', '0 0 24 24');
  svg.setAttribute('class', cls);
  svg.setAttribute('aria-hidden', 'true');
  svg.setAttribute('focusable', 'false');
  for (const shape of ICONS[name] as Shape[]) {
    let node: SVGElement;
    if (shape[0] === 'path') {
      node = document.createElementNS(NS, 'path');
      node.setAttribute('d', shape[1]);
    } else if (shape[0] === 'circle') {
      node = document.createElementNS(NS, 'circle');
      node.setAttribute('cx', String(shape[1]));
      node.setAttribute('cy', String(shape[2]));
      node.setAttribute('r', String(shape[3]));
    } else {
      node = document.createElementNS(NS, 'rect');
      node.setAttribute('x', String(shape[1]));
      node.setAttribute('y', String(shape[2]));
      node.setAttribute('width', String(shape[3]));
      node.setAttribute('height', String(shape[4]));
      node.setAttribute('rx', String(shape[5]));
    }
    svg.appendChild(node);
  }
  return svg;
}

export function swapIcon(host: Element, name: IconName, cls?: string): void {
  const old = host.querySelector('svg');
  const next = icon(name, cls ?? old?.getAttribute('class') ?? 'ic');
  if (old) old.replaceWith(next);
  else host.prepend(next);
}
