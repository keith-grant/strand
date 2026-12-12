/*
 * Keyboard shortcuts, written as the writer sees them. Menus and hints show these; the page handles every one itself
 * (file commands and Check grammar in app.ts, scene commands in the editor's keymap), so they work the same in the app
 * and through Playwright's web input in the application tests. Why the page handles keys rather than the native menu: see
 * "Keys" at the top of ui/menubar.ts.
 */
export const KEYS = {
  new: 'Ctrl+N', open: 'Ctrl+O', save: 'Ctrl+S', saveAs: 'Ctrl+Shift+S', export: 'Ctrl+E',
  undo: 'Ctrl+Z', redo: 'Ctrl+Y', cut: 'Ctrl+X', copy: 'Ctrl+C', paste: 'Ctrl+V', selectAll: 'Ctrl+A',
  newScene: 'Ctrl+Shift+E', split: 'Ctrl+Shift+Enter', merge: 'Ctrl+Shift+M',
  grammar: 'Ctrl+Shift+G',
} as const;

/** The same keys in CodeMirror's notation, for the editor's keymap: 'Ctrl+Shift+E' becomes 'Mod-Shift-e'. */
export const codeMirrorKey = (keys: string) =>
  keys.replace(/^Ctrl\+/, 'Mod+').replaceAll('+', '-').replace(/-([A-Z])$/, (_, letter: string) => '-' + letter.toLowerCase());

/** Whether a key press is `keys`, e.g. 'Ctrl+Shift+S'. */
export function isKey(e: KeyboardEvent, keys: string) {
  const parts = keys.split('+'), key = parts.pop()!;
  return e.ctrlKey === parts.includes('Ctrl') && e.shiftKey === parts.includes('Shift') && e.altKey === parts.includes('Alt')
    && !e.metaKey && e.key.toLowerCase() === key.toLowerCase();
}
