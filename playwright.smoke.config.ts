/*
 * Smoke tests: the real app, with its real Rust side, started on a test book and driven through WebView2's remote
 * debugging. Run with `pnpm test:smoke`; Strand's window appears while they run. tests/smoke/build.ts builds the smoke
 * copy of the app first.
 */
import {defineConfig} from '@playwright/test';

export default defineConfig({
  testDir: 'tests/smoke',
  globalSetup: './tests/smoke/build.ts',
  globalTeardown: './tests/smoke/clean-up.ts',
  outputDir: 'test-results/smoke',
  // One Strand at a time: every run uses the same debugging port and WebView2 data folder.
  workers: 1,
  timeout: 60_000,
  expect: {timeout: 15_000},
  reporter: 'list',
});
