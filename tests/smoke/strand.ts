/*
 * Drives the real Strand app for the smoke tests. Each test's book is written as a real .strand file; the smoke copy
 * of Strand (built by build.ts) is started on it with `--open`, and Playwright connects to its window through
 * WebView2's remote debugging. The real app has no test hooks, so everything is checked as a writer would see it,
 * or by reading the saved file.
 */
import {type ChildProcess, execFileSync, spawn} from 'node:child_process';
import {mkdtempSync, rmSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join, resolve} from 'node:path';
import {DatabaseSync} from 'node:sqlite';
import {type Browser, chromium, expect, type Page, test as base} from '@playwright/test';
import type {Project} from '../../src/model';

const ROOT = resolve(import.meta.dirname, '../..');
const TARGET = join(ROOT, 'src-tauri/target/smoke');

/** The smoke copy of Strand: where it's built, and how it differs from the real app. */
export const SMOKE = {
  /** The real app's configuration, which the smoke copy's is based on. */
  config: join(ROOT, 'src-tauri/tauri.conf.json'),
  targetDir: TARGET,
  overlay: join(TARGET, 'smoke.conf.json'),
  exe: join(TARGET, 'debug/strand.exe'),
  port: 9333,
  /** An identity of its own, so its local data folder (where WebView2 keeps its browser profile) is separate from
   *  the real app's, and the two never share a browser. */
  identifier: 'org.strand.writer.smoke',
  dataFolder: join(process.env.LOCALAPPDATA ?? '', 'org.strand.writer.smoke'),
};

const pause = (ms: number) => new Promise(done => setTimeout(done, ms));

/** Wait until nothing answers on the debugging port, so a new Strand gets its own browser rather than joining one
 *  that's still closing. */
async function portFree() {
  for (const until = Date.now() + 15_000; Date.now() < until; await pause(200)) {
    try { await fetch(`http://127.0.0.1:${SMOKE.port}/json/version`); } catch { return; }
  }
  throw Error(`Something is still answering on port ${SMOKE.port}. Is another smoke run, or its Strand, still going?`);
}

/** Write a project as a .strand file, as Strand saves one (format version 2). */
function writeBook(path: string, project: Project) {
  const db = new DatabaseSync(path);
  db.exec(`CREATE TABLE project (singleton INTEGER PRIMARY KEY CHECK(singleton=1), root TEXT NOT NULL);
           CREATE TABLE nodes (id TEXT PRIMARY KEY, title TEXT NOT NULL, prose TEXT NOT NULL);
           CREATE TABLE dictionary (word TEXT PRIMARY KEY);
           CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
           PRAGMA user_version = 2;`);
  db.prepare('INSERT INTO project VALUES (1, ?)').run(project.root);
  for (const n of project.nodes) db.prepare('INSERT INTO nodes VALUES (?, ?, ?)').run(n.id, n.title, n.prose);
  for (const w of project.words) db.prepare('INSERT INTO dictionary VALUES (?)').run(w);
  for (const [key, value] of Object.entries(project.settings)) db.prepare('INSERT INTO settings VALUES (?, ?)').run(key, JSON.stringify(value));
  db.close();
}

/** Read a .strand file back. */
function readBook(path: string): Project {
  const db = new DatabaseSync(path, {readOnly: true});
  const rows = (sql: string) => db.prepare(sql).all() as Record<string, string>[];
  const project: Project = {
    root: rows('SELECT root FROM project')[0].root,
    nodes: rows('SELECT id, title, prose FROM nodes').map(({id, title, prose}) => ({id, title, prose})),
    words: rows('SELECT word FROM dictionary').map(r => r.word),
    settings: Object.fromEntries(rows('SELECT key, value FROM settings').map(r => [r.key, JSON.parse(r.value)])) as Project['settings'],
  };
  db.close();
  return project;
}

export class Strand {
  /** This test's book. */
  readonly file: string;
  private app: ChildProcess | null = null;
  private browser: Browser | null = null;
  private window: Page | null = null;

  constructor(folder: string) {
    this.file = join(folder, 'book.strand');
  }

  /** Write `project` as the book, and start Strand on it. */
  async start(project: Project) {
    writeBook(this.file, project);
    await this.launch();
  }

  /** Close Strand and start it again on the same book. */
  async restart() {
    await this.stop();
    await this.launch();
  }

  private async launch() {
    await portFree();
    this.app = spawn(SMOKE.exe, ['--open', this.file], {stdio: 'ignore'});
    for (const until = Date.now() + 30_000; !this.browser; await pause(250)) {
      try { this.browser = await chromium.connectOverCDP(`http://127.0.0.1:${SMOKE.port}`); }
      catch { if (Date.now() > until) throw Error('Strand’s window wasn’t reachable within 30 seconds'); }
    }
    this.window = this.browser.contexts()[0]?.pages()[0] ?? null;
    if (!this.window) throw Error('Connected to Strand, but found no window');
    await expect(this.editor).toBeVisible();
  }

  /** Close Strand the normal way, as clicking its × does, and wait for it to finish. */
  async close() {
    await this.browser?.close().catch(() => {}); // only disconnects Playwright
    this.browser = this.window = null;
    const app = this.app;
    this.app = null;
    if (!app || app.exitCode !== null) return;
    const exited = new Promise(done => app.once('exit', done));
    execFileSync('taskkill', ['/pid', String(app.pid)], {stdio: 'ignore'}); // without /F: asks the window to close
    await exited;
    await portFree();
  }

  /** Close Strand at once, as if it were ended from Task Manager: anything unsaved is lost. */
  async stop() {
    await this.browser?.close().catch(() => {});
    this.browser = this.window = null;
    const app = this.app;
    this.app = null;
    if (app && app.exitCode === null) {
      const exited = new Promise(done => app.once('exit', done));
      app.kill();
      await exited;
    }
    await portFree();
  }

  /** The book as saved on disk. */
  saved(): Project { return readBook(this.file); }

  // ---- What's on screen ----

  get page(): Page {
    if (!this.window) throw Error('Strand isn’t running');
    return this.window;
  }
  get editor() { return this.page.locator('.cm-content'); }
  get status() { return this.page.getByRole('status'); }
  get grammarSwitch() { return this.page.getByRole('checkbox', {name: 'Grammar'}); }
  get spellingMark() { return this.page.locator('.cm-misspelt'); }
  get grammarMark() { return this.page.locator('.cm-grammar'); }
  treeRow(title: string) { return this.page.locator('aside .tree-node').filter({has: this.page.locator('.name').getByText(title, {exact: true})}); }
  menuItem(label: string) { return this.page.locator('.popup-menu').getByRole('menuitem', {name: label, exact: true}); }

  // ---- Actions ----

  /** Click into the text, go to its end and type. */
  async typeAtEnd(text: string) {
    await this.editor.click();
    await this.page.keyboard.press('Control+End');
    await this.page.keyboard.type(text);
  }

  /** Press Ctrl+S and wait until the status bar says the book is saved. */
  async save() {
    await this.page.keyboard.press('Control+s');
    await expect(this.status).toHaveText(/•\s+Saved(\s|$)/);
  }
}

/** Each test gets a temporary folder for its book, and Strand closed again afterwards. */
export const test = base.extend<{strand: Strand}>({
  strand: async ({}, use) => {
    const folder = mkdtempSync(join(tmpdir(), 'strand-smoke-'));
    const strand = new Strand(folder);
    await use(strand);
    await strand.stop();
    rmSync(folder, {recursive: true, force: true});
  },
});

export {expect};
