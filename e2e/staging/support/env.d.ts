/**
 * The staging suite runs inside Node (Playwright's runner), so `process` and `node:fs` exist at run time. The e2e
 * project carries no @types/node, so the two things this suite actually uses are declared here instead of pulling a
 * type package into a project that deliberately keeps its dependencies to Playwright alone.
 */
declare const process: { env: Record<string, string | undefined>; argv: string[] }

declare module 'node:fs' {
  export function appendFileSync(path: string, data: string): void
  export function readFileSync(path: string, encoding: 'utf8'): string
  export function writeFileSync(path: string, data: string): void
}
