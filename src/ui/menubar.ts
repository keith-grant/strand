/*
 * The menu bar: what's in it, described here, and shown as the window's native menu by native-menu.ts.
 *
 * WHY THE MENU IS DEFINED IN TYPESCRIPT, NOT RUST
 *
 * It looks odd for a native menu to be defined in the web page. Here is the reasoning, so it can be revisited
 * properly rather than rediscovered.
 *
 * 1. It is still a real Windows menu. Tauri offers the same menu functions in Rust and in JavaScript; the JavaScript
 *    ones (@tauri-apps/api/menu) are messengers. native-menu.ts calls MenuItem.new(…), which sends a message to
 *    Tauri's Rust side inside the Strand app, which builds the item with the muda crate, which calls the Windows menu
 *    functions. A click travels back the same way: Windows → muda → Tauri → the page, which runs the command. Rust
 *    and Windows build the menu either way; the only question is which side gives the instructions.
 *
 * 2. The page gives them because the page holds Strand's state. The Rust side (src-tauri/src/main.rs) is a set of
 *    services that keep nothing about the book between calls: it loads and saves whole books, exports, and checks
 *    spelling and grammar. Everything a menu depends on is in the page:
 *    - the commands: what New scene, Split, Undo, Check grammar etc. do (editor, Session, checkers);
 *    - what's greyed out: whether Split applies, whether there's anything to undo, whether text is selected. This
 *      comes from the editor's state (text, caret, selection, undo history), which is CodeMirror's and lives in the
 *      page whatever else changes;
 *    - ticks and changing lists: the grammar switch and the rules turned off belong to the open book (Session).
 *
 * 3. Defined in Rust, the menu would be split across two places: its layout and labels in Rust, its commands and
 *    state in the page. Every click would need a message from Rust to the page, and every change in what's greyed
 *    out (which can happen on any caret move) a message back. The page would still work everything out; Rust would
 *    only pass it on. So the TypeScript version is the Rust version without the extra hop.
 *
 * 4. This follows from where state lives, and that was an early default (the usual shape of a Tauri app), not a
 *    deliberate product decision. Keeping the book in the page was discussed and kept on 2026-12-09. If the book ever
 *    moves into Rust, revisit where the menu is defined too, though editor-driven states (Split, Undo, Cut/Copy)
 *    would still come from the page.
 *
 * THE COST, AND THE WAY OUT IF IT MATTERS
 *
 * The page has to load before it can make the menu, so the menu bar appears a moment after the window opens, and the
 * window may jump as it does. If that becomes a problem, the middle way is for Rust to build the menu at startup
 * (layout, labels, key text, an id per item) and for the page to handle clicks and set greying and ticks by id.
 *
 * KEYS: SHOWN BY THE MENU, HANDLED BY THE PAGE
 *
 * A native menu can own its shortcuts (Windows catches the key at the window and runs the item). Strand's menu
 * doesn't: it only shows each command's keys as text, and the page handles every key itself (keys.ts). Reasons:
 * - Playwright sends key presses straight into WebView2, rather than through the native window where a menu catches
 *   keys. The application tests use FlaUI for native controls and Playwright .NET for editor input.
 * - One owner per key means a key can never run a command twice (once from the menu, once from the page).
 *
 * TESTING
 *
 * - Reqnroll scenarios run against the real application. Playwright .NET uses keys and the editor's context menu;
 *   FlaUI reaches native menus and file dialogs. The hybrid scenario edits nested prose, invokes File > Save as,
 *   restarts Strand and checks identities and content. See the root README's Tests section.
 */

export interface Command {
  label: string;
  /** Shown beside the label, e.g. 'Ctrl+S'. Display only. */
  keys?: string;
  run(): unknown;
  /** Greyed out when this returns false. */
  enabled?(): boolean;
  /** Makes it an item with a tick, shown when this returns true. */
  checked?(): boolean;
}

export const separator = 'separator';

export interface Submenu {
  /** May mark a letter for Alt+letter with &, as Windows menus do ('&File'); && is a plain &. */
  label: string;
  /** Fixed entries, or a list worked out afresh whenever the menu bar is refreshed. */
  items: Entry[] | (() => Command[]);
  enabled?(): boolean;
}

export type Entry = Command | Submenu | typeof separator;

/** The menus, left to right. */
export type MenuBarSpec = Submenu[];

export interface MenuBar {
  /** Bring greyed-out items, ticks and changing lists up to date. */
  refresh(): void;
}

export const isSubmenu = (e: Entry): e is Submenu => typeof e === 'object' && 'items' in e;

/** A label as plain text, without its & marks. */
export const plainLabel = (label: string) => label.replace(/&(&?)/g, '$1');

/** A label for text that isn't ours (e.g. a rule's name), so any & in it shows as itself. */
export const literalLabel = (text: string) => text.replaceAll('&', '&&');

/** Run a command; any failure is shown to the user. */
export const runCommand = (c: Command) => Promise.resolve().then(() => c.run()).catch(e => alert(String(e)));
