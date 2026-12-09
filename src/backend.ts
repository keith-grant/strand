/*
 * Everything Strand asks of the desktop side (the Rust commands in src-tauri, file dialogs, the clipboard, the menu
 * bar and the window), in one typed place. Tests swap in a fake at this seam (or at Tauri's IPC layer underneath it).
 */
import {invoke} from '@tauri-apps/api/core';
import {getCurrentWindow} from '@tauri-apps/api/window';
import {open, save} from '@tauri-apps/plugin-dialog';
import {readText, writeText} from '@tauri-apps/plugin-clipboard-manager';
import type {Project} from './model';
import type {SpellIssue} from './checking/spelling';
import type {GrammarIssue} from './checking/grammar';
import type {MenuBar, MenuBarSpec} from './ui/menubar';
import {nativeMenuBar} from './ui/native-menu';

const STRAND = {name: 'Strand project', extensions: ['strand']};

export const backend = {
  /** The book named on the command line (`strand --open <file>`), if any. */
  startupFile: () => invoke<string | null>('startup_file'),
  saveProject: (path: string, project: Project) => invoke<void>('save_project', {path, project}),
  loadProject: (path: string) => invoke<Project>('load_project', {path}),
  exportMarkdown: (path: string, prose: string) => invoke<void>('export_markdown', {path, prose}),

  spellCheck: (language: string, texts: string[]) => invoke<{language: string; issues: SpellIssue[][]}>('spell_check', {language, texts}),
  spellSuggest: (language: string, word: string) => invoke<string[]>('spell_suggest', {language, word}),
  grammarCheck: (texts: string[]) => invoke<GrammarIssue[][]>('grammar_check', {texts}),

  /** Ask where to open a project from; null if cancelled. */
  chooseProjectToOpen: async () => {
    const path = await open({multiple: false, filters: [STRAND]});
    return typeof path === 'string' ? path : null;
  },
  /** Ask where to save a project; null if cancelled. */
  chooseProjectSaveAs: () => save({filters: [STRAND]}),
  /** Ask where to export Markdown; null if cancelled. */
  chooseMarkdownExport: () => save({filters: [{name: 'Markdown', extensions: ['md']}]}),

  readClipboard: () => readText(),
  writeClipboard: (text: string) => writeText(text),

  /** Give the window its menu bar: a native Windows menu, built from a description made in the page (ui/menubar.ts
   *  explains why it's made from the page). Test mode replaces this with no menu bar at all. */
  showMenuBar: (spec: MenuBarSpec): Promise<MenuBar> => nativeMenuBar(spec),
  /** Close the window, as its × does. */
  closeWindow: () => getCurrentWindow().close(),
};

export type Backend = typeof backend;
