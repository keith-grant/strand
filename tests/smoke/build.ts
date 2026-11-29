/*
 * Before the smoke tests: build the smoke copy of Strand into src-tauri/target/smoke. It's a debug build of the real
 * app with an identity of its own (so its WebView2 data is kept apart from the real app's) and a remote debugging
 * port for Playwright. Both go in a config overlay written from tauri.conf.json, so the window's other settings
 * can't drift, and the real app's configuration is untouched. After the first build (a few minutes), only changes
 * are rebuilt.
 */
import {execSync} from 'node:child_process';
import {mkdirSync, readFileSync, writeFileSync} from 'node:fs';
import {SMOKE} from './strand';

export default function buildSmokeCopy() {
  const config = JSON.parse(readFileSync(SMOKE.config, 'utf8'));
  const windows = config.app.windows.map((window: object) => ({
    ...window,
    // Tauri's own default arguments, which setting any arguments replaces, plus the debugging port.
    additionalBrowserArgs: `--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection --remote-debugging-port=${SMOKE.port}`,
  }));
  mkdirSync(SMOKE.targetDir, {recursive: true});
  writeFileSync(SMOKE.overlay, JSON.stringify({identifier: SMOKE.identifier, app: {windows}}, null, 2));
  execSync(`pnpm tauri build --debug --config "${SMOKE.overlay}"`, {stdio: 'inherit', env: {...process.env, CARGO_TARGET_DIR: SMOKE.targetDir}});
}
