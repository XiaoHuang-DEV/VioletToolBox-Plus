/**
 * Minimal ambient declarations for the Node test runner modules used by the
 * frontend test suite. The runtime ships with Node itself; the project does
 * not pull the full @types/node dependency into the web app bundle.
 */

declare module "node:test" {
  export function test(name: string, fn: () => void | Promise<void>): void;
}

declare module "node:assert/strict" {
  interface AssertStrict {
    equal(actual: unknown, expected: unknown, message?: string): void;
    deepEqual(actual: unknown, expected: unknown, message?: string): void;
    match(actual: string, regex: RegExp, message?: string): void;
  }
  const assert: AssertStrict;
  export default assert;
}
