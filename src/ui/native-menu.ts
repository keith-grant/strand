/*
 * Builds the menu bar described in menubar.ts as the window's own (native) Windows menu, and keeps it up to date.
 * Why this is done from the page rather than from Rust is explained at the top of menubar.ts.
 *
 * How it works:
 * - Each MenuItem.new / Submenu.new / setEnabled / setChecked call below is a message to Tauri's Rust side, which
 *   makes or changes the real menu through the muda crate. Clicks come back to the page through each item's `action`.
 * - Key text: an item's keys go after a tab in its label ('Save\tCtrl+S'). Windows right-aligns text after a tab,
 *   which is how shortcuts are normally shown. No `accelerator` is given, deliberately: that would make the menu own
 *   the key, and the page already handles it (see "Keys" in menubar.ts).
 * - Updating: greyed-out states, ticks and changing lists are worked out by the page (menubar.ts descriptions) and
 *   sent here by refresh(). Each update is a message to Rust, and refresh runs on every caret move, so each item
 *   remembers what it last showed and only sends changes, and refreshes run one at a time.
 */
import {CheckMenuItem, Menu, MenuItem, PredefinedMenuItem, Submenu as NativeSubmenu} from '@tauri-apps/api/menu';
import {type Command, type Entry, type MenuBar, type MenuBarSpec, type Submenu, isSubmenu, runCommand, separator} from './menubar';

const text = (c: Command) => c.keys ? `${c.label}\t${c.keys}` : c.label;

export async function nativeMenuBar(spec: MenuBarSpec): Promise<MenuBar> {
  /** How each item brings itself up to date. Each remembers what it last showed, so only changes reach Windows. */
  const updates: (() => Promise<void>)[] = [];

  /** Keep a greyed-out state up to date, if it can change. */
  function trackEnabled(native: {setEnabled(on: boolean): Promise<void>}, enabled: (() => boolean) | undefined, shown: boolean) {
    if (enabled) updates.push(async () => { const now = enabled(); if (now !== shown) { shown = now; await native.setEnabled(now); } });
  }

  async function item(c: Command) {
    const enabled = c.enabled?.() ?? true;
    if (c.checked) {
      const checked = c.checked;
      let shown = checked();
      const native: CheckMenuItem = await CheckMenuItem.new({
        text: text(c), enabled, checked: shown,
        // Windows may flip the tick itself when clicked, so set it from the command's result either way.
        action: () => void runCommand(c).then(async () => { shown = checked(); await native.setChecked(shown); refresh(); }),
      });
      updates.push(async () => { const now = checked(); if (now !== shown) { shown = now; await native.setChecked(now); } });
      trackEnabled(native, c.enabled, enabled);
      return native;
    }
    const native = await MenuItem.new({text: text(c), enabled, action: () => void runCommand(c).then(refresh)});
    trackEnabled(native, c.enabled, enabled);
    return native;
  }

  async function submenu(s: Submenu): Promise<NativeSubmenu> {
    const enabled = s.enabled?.() ?? true;
    const native = await NativeSubmenu.new({text: s.label, enabled, items: Array.isArray(s.items) ? await entries(s.items) : []});
    if (!Array.isArray(s.items)) {
      const list = s.items;
      let shown = '';
      updates.push(async () => {
        const now = list(), key = JSON.stringify(now.map(text));
        if (key === shown) return;
        shown = key;
        for (const old of await native.items()) { await native.remove(old); await old.close(); }
        for (const c of now) await native.append(await MenuItem.new({text: text(c), action: () => void runCommand(c).then(refresh)}));
      });
    }
    trackEnabled(native, s.enabled, enabled);
    return native;
  }

  async function entries(list: Entry[]) {
    const out = [];
    for (const e of list) out.push(e === separator ? await PredefinedMenuItem.new({item: 'Separator'}) : isSubmenu(e) ? await submenu(e) : await item(e));
    return out;
  }

  // Refreshes come often (every caret move) and each takes a moment, so run one at a time, and once more at the end
  // if any were asked for meanwhile.
  let running = false, again = false;
  function refresh() {
    if (running) { again = true; return; }
    running = true;
    void (async () => {
      do {
        again = false;
        for (const update of updates) await update();
      } while (again);
    })().catch(e => console.error('Couldn’t update the menu:', e)).finally(() => { running = false; });
  }

  const menus = [];
  for (const s of spec) menus.push(await submenu(s));
  await (await Menu.new({items: menus})).setAsWindowMenu();
  refresh();
  return {refresh};
}
