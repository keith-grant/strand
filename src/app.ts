/*
 * The application: builds the screen and connects the open book (Session), the editor, spelling and grammar
 * checking, and the menu bar, tree, status bar and right-click menus.
 */
import {redo, redoDepth, selectAll, undo, undoDepth} from '@codemirror/commands';
import type {EditorState} from '@codemirror/state';
import type {EditorView} from '@codemirror/view';
import {backend} from './backend';
import {Grammar, ruleName} from './checking/grammar';
import {Spelling} from './checking/spelling';
import {expand, stripMarkers} from './editor/markers';
import {SceneEditor} from './editor/scene-editor';
import {KEYS, isKey} from './keys';
import {type Place, type Project, newProject, node, subtree} from './model';
import {Session} from './session';
import {el} from './ui/dom';
import {type Command, type MenuBar, type MenuBarSpec, literalLabel, runCommand, separator} from './ui/menubar';
import {renameBox} from './ui/rename';
import {StatusBar} from './ui/status';
import {attachTextMenu} from './ui/text-menu';
import {renderTree} from './ui/tree';

/** Spelling language. British English for now; could become a per-book setting. */
const LANGUAGE = 'en-GB';

export interface App {
  session: Session;
  editor: SceneEditor;
  /** Switch to a project as if it had just been opened from `path` (or created, if null). */
  load(project: Project, path: string | null): void;
}

export function startApp(root: HTMLElement): App {
  // ---- Layout ----
  const tree = el('aside'), main = el('main'), footer = el('footer');
  const heading = el('div', '', 'heading'), title = el('input', '', 'title'), host = el('div');
  heading.append(title);
  main.append(heading, host);
  const layout = el('div', '', 'layout');
  layout.append(tree, main);
  root.append(layout, footer);
  /** Shown once the desktop side has made it; until then, nothing to bring up to date. */
  let menuBar: MenuBar = {refresh() {}};

  // ---- The book, the checkers and the editor ----
  const status = new StatusBar(footer, () => {
    const id = editor.activeScene()?.id ?? session.openId, here = session.totals.get(id);
    return [
      session.path ?? 'Unsaved project',
      `${(session.totals.get(session.project.root)?.total ?? 0).toLocaleString()} words in total`,
      here && `In “${session.titles.get(id) ?? 'Untitled'}”: ${here.own.toLocaleString()} words` + (here.total !== here.own ? ` (${here.total.toLocaleString()} with sub-scenes)` : ''),
      session.saved ? 'Saved' : 'Unsaved',
    ];
  });
  const say = (text: string) => status.say(text);
  const session = new Session(backend, {changed: () => status.update(), message: say});
  const spelling = new Spelling({language: LANGUAGE, accepted: word => session.accepts(word), report: say});
  const grammar = new Grammar({
    enabled: () => session.project.settings.grammar,
    ruleOff: rule => session.project.settings.grammarOffRules.includes(rule),
    report: say,
  });
  let syncTimer: ReturnType<typeof setTimeout> | undefined;
  const editor = new SceneEditor(host, session.titles, {
    changed: structure => {
      session.changed();
      clearTimeout(syncTimer);
      // Structure changes show in the tree at once; word counts after a pause in typing.
      if (structure) syncNow(); else syncTimer = setTimeout(syncNow, 400);
    },
    selectionChanged: () => { status.update(); menuBar.refresh(); },
    open: id => openNode(id),
    rename: id => renameScene(id),
    message: say,
  }, [spelling.extension, grammar.extension]);
  session.editorText = () => editor.text();

  function syncNow() {
    clearTimeout(syncTimer);
    session.sync();
    showTree();
    status.update();
  }

  function showTree() {
    renderTree(tree, session, {open: openNode, move: moveNode});
  }

  /** Show the open node in the editor, and everything else that depends on it. */
  function loadEditor() {
    title.value = node(session.project, session.openId).title;
    editor.load(expand(session.project, session.openId));
    showTree();
    status.update();
    menuBar.refresh();
  }

  function load(project: Project, path: string | null) {
    session.reset(project, path);
    editor.clearCollapsed();
    loadEditor();
  }

  function openNode(id: string) {
    if (id !== session.openId) {
      clearTimeout(syncTimer);
      session.open(id);
      loadEditor();
    }
    editor.focus();
  }

  // ---- Titles ----

  function setTitle(id: string, value: string) {
    session.setTitle(id, value);
    if (id === session.openId) title.value = value;
    editor.refresh();
    showTree();
  }

  /** Show a small text box over a scene's margin title. */
  function renameScene(id: string) {
    const label = host.querySelector<HTMLElement>(`.cm-scene-label[data-id="${id}"] .name`)?.getBoundingClientRect();
    const caret = editor.view.coordsAtPos(editor.view.state.selection.main.head);
    const width = 220;
    renameBox({
      width,
      left: Math.max(8, label ? label.right - width + 8 : (caret?.left ?? 200)),
      top: (label?.top ?? caret?.top ?? 100) - 4,
      value: session.titles.get(id) ?? '',
      commit: value => { if (value !== session.titles.get(id)) setTitle(id, value); },
      done: refocus => { if (refocus) editor.focus(); },
    });
  }

  title.placeholder = 'Untitled';
  title.setAttribute('aria-label', 'Title');
  title.oninput = () => {
    session.setTitle(session.openId, title.value);
    showTree();
  };
  title.onkeydown = e => { if (e.key === 'Enter') { e.preventDefault(); editor.focus(); } };

  // ---- Moving nodes (from the tree) ----

  /** Move a node before or after another, or to the end of it. Within the open text this is an ordinary, undoable
   *  edit; otherwise it's made in the stored model and the editor reloaded. */
  function moveNode(id: string, target: string, where: Place) {
    const {project} = session;
    if (id === target || id === project.root || (target === project.root && where !== 'inside')) return;
    syncNow();
    if (subtree(project, id).includes(target)) { say('A scene can’t be moved inside itself.'); return; }
    if (editor.place(id, target === session.openId ? null : target, where)) return;
    session.move(id, target, where);
    loadEditor();
    say(`Moved “${session.titles.get(id) ?? 'Untitled'}”. (Moves reaching outside the open text can’t be undone with ${KEYS.undo}.)`);
  }

  // ---- Grammar for this book, and turning rules back on ----

  function setGrammar(on: boolean) {
    session.setGrammar(on);
    grammar.redraw(editor.view);
    menuBar.refresh();
  }
  function setRule(rule: string, on: boolean) {
    session.setRule(rule, on);
    grammar.redraw(editor.view);
    menuBar.refresh();
  }

  // ---- Clipboard (through the desktop side, so scene markers never reach it) ----

  function copy(cut: boolean) {
    const view = editor.view, {from, to} = view.state.selection.main;
    if (from === to) return;
    backend.writeClipboard(stripMarkers(view.state.sliceDoc(from, to)))
      .then(() => { if (cut) view.dispatch({changes: {from, to}, userEvent: 'delete.cut'}); })
      .catch(e => say('Couldn’t use the clipboard: ' + String(e)));
  }
  function paste() {
    backend.readClipboard()
      .then(text => { if (text) editor.view.dispatch({...editor.view.state.replaceSelection(text), userEvent: 'input.paste', scrollIntoView: true}); })
      .catch(() => say('There’s no text on the clipboard to paste.'));
  }

  // ---- Right-click menu in the text ----

  attachTextMenu({
    editor, spelling, grammar, copy, paste,
    addWord: word => {
      session.addWord(word);
      spelling.redraw(editor.view);
      say(`Added “${word}” to this book’s dictionary.`);
    },
    turnOffRule: rule => {
      setRule(rule, false);
      say(`Turned off “${ruleName(rule)}” for this book. To turn it back on: Tools › Grammar rules turned off.`);
    },
  });

  // ---- Menu bar ----
  // Described here, in the page, because the commands and everything that greys items out or ticks them live here;
  // native-menu.ts turns the description into the window's Windows menu. The full reasoning, the cost, and how the
  // menu is tested are at the top of ui/menubar.ts.

  /** Before switching projects: save what can be saved, and ask before throwing anything away. */
  const canSwitch = async () => await session.settle() || confirm('Discard the unsaved project?');
  /** Report a failed file action in the status bar, rather than letting it go unnoticed. */
  const failed = (what: string) => (e: unknown) => say(`${what} ${String(e)}`);
  const openFile = async () => {
    if (!await canSwitch()) return;
    if (await session.openFile()) { editor.clearCollapsed(); loadEditor(); }
  };

  /** File commands have keys that work anywhere in the window (see below), as does Check grammar. */
  const file = {
    new: {label: 'New', keys: KEYS.new, run: async () => { if (await canSwitch()) load(newProject(), null); }},
    open: {label: 'Open…', keys: KEYS.open, run: () => openFile().catch(failed('Not opened.'))},
    save: {label: 'Save', keys: KEYS.save, run: () => session.save().catch(failed('Save failed:'))},
    saveAs: {label: 'Save as…', keys: KEYS.saveAs, run: () => session.saveAs().catch(failed('Save failed:'))},
    export: {label: 'Export Markdown…', keys: KEYS.export, run: () => session.exportMarkdown().catch(failed('Export failed:'))},
  } satisfies Record<string, Command>;

  /** Which scene commands make sense here, worked out once per editor state however often it's asked. */
  let availableIn: EditorState | null = null, available = editor.available();
  const can = () => {
    if (availableIn !== editor.view.state) { availableIn = editor.view.state; available = editor.available(); }
    return available;
  };
  const inEditor = (command: (view: EditorView) => unknown) => () => { command(editor.view); editor.focus(); };
  const hasSelection = () => !editor.view.state.selection.main.empty;
  const settings = () => session.project.settings;
  /** Like the file commands, its key works anywhere in the window (see below). */
  const checkGrammar = {label: 'Check grammar', keys: KEYS.grammar, checked: () => settings().grammar, run: () => setGrammar(!settings().grammar)} satisfies Command;

  const menus: MenuBarSpec = [
    {label: '&File', items: [
      file.new, file.open, separator, file.save, file.saveAs, file.export,
      separator,
      {label: 'Exit', run: () => backend.closeWindow()},
    ]},
    {label: '&Edit', items: [
      {label: 'Undo', keys: KEYS.undo, run: inEditor(undo), enabled: () => undoDepth(editor.view.state) > 0},
      {label: 'Redo', keys: KEYS.redo, run: inEditor(redo), enabled: () => redoDepth(editor.view.state) > 0},
      separator,
      {label: 'Cut', keys: KEYS.cut, run: () => copy(true), enabled: hasSelection},
      {label: 'Copy', keys: KEYS.copy, run: () => copy(false), enabled: hasSelection},
      {label: 'Paste', keys: KEYS.paste, run: paste},
      separator,
      {label: 'Select all', keys: KEYS.selectAll, run: inEditor(selectAll)},
    ]},
    {label: '&Scene', items: [
      {label: 'New scene', keys: KEYS.newScene, run: () => editor.newScene(), enabled: () => can().newScene},
      {label: 'Split here', keys: KEYS.split, run: () => editor.split(), enabled: () => can().split},
      separator,
      {label: 'Merge with previous', run: () => editor.mergeWith(-1), enabled: () => can().mergePrevious},
      {label: 'Merge with next', run: () => editor.mergeWith(1), enabled: () => can().mergeNext},
      {label: 'Merge selected scenes', keys: KEYS.merge, run: () => editor.mergeSelection(), enabled: () => can().merge},
    ]},
    {label: '&Tools', items: [
      checkGrammar,
      {
        label: 'Grammar rules turned off',
        enabled: () => settings().grammar && settings().grammarOffRules.length > 0,
        items: () => settings().grammarOffRules.map(rule => ({label: literalLabel(`Turn “${ruleName(rule)}” back on`), run: () => setRule(rule, true)})),
      },
    ]},
  ];
  backend.showMenuBar(menus).then(bar => { menuBar = bar; bar.refresh(); }).catch(failed('Couldn’t show the menu bar:'));

  window.addEventListener('keydown', e => {
    const command = [...Object.values(file), checkGrammar].find(c => isKey(e, c.keys));
    if (command) {
      e.preventDefault();
      void runCommand(command);
    }
  });
  window.addEventListener('beforeunload', e => { if (session.unsaved) { e.preventDefault(); e.returnValue = ''; } });

  loadEditor();
  // A book named on the command line (strand --open <file>) opens straight away. If it can't be opened, the status
  // bar says why and the new book stays.
  backend.startupFile()
    .then(async path => { if (path) { await session.openPath(path); editor.clearCollapsed(); loadEditor(); } })
    .catch(failed('Not opened.'));
  return {session, editor, load};
}
