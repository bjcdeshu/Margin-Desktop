// Minimal typing for the one Node API the static safety test uses (Vitest runs on Node).
declare module 'node:fs' {
  export function readFileSync(path: URL | string, encoding: 'utf8'): string;
}
