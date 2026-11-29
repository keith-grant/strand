/*
 * After the smoke tests: remove the smoke copy's local data folder (WebView2's browser profile). Strand removes it
 * itself when it closes normally, but most tests end it abruptly, as a crash would, so it's left for this.
 */
import {rmSync} from 'node:fs';
import {SMOKE} from './strand';

export default function cleanUp() {
  rmSync(SMOKE.dataFolder, {recursive: true, force: true, maxRetries: 20, retryDelay: 250});
}
