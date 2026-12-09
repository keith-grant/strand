/*
 * Smoke tests: the real app, with its real Rust side, hangs together. Behaviour in detail is the acceptance tests'
 * job; these check where the screen meets the desktop side: opening, saving, spelling, grammar and settings.
 */
import {existsSync} from 'node:fs';
import {book} from '../../src/testing/book';
import {expect, SMOKE, test} from './strand';

test('opens the book named on the command line', async ({strand}) => {
  await strand.start(book({Manuscript: 'Before {{Letter}} after.', Letter: 'She read the note.'}));
  await expect(strand.editor).toHaveText('Before She read the note. after.');
  await expect(strand.treeRow('Letter')).toBeVisible();
  await expect(strand.status).toContainText('book.strand');
});

test('saves to the file, and the saved text is there after a restart', async ({strand}) => {
  await strand.start(book({Manuscript: 'It began.'}));
  await strand.typeAtEnd(' It ended.');
  await strand.save();
  expect(strand.saved().nodes[0].prose).toBe('It began. It ended.');
  await strand.restart();
  await expect(strand.editor).toHaveText('It began. It ended.');
});

test('marks spelling mistakes using Windows’ spell checker, and offers its correction', async ({strand}) => {
  await strand.start(book({Manuscript: 'She sat on teh mat.'}));
  await expect(strand.spellingMark).toHaveText('teh');
  await strand.spellingMark.click({button: 'right'});
  await expect(strand.menuItem('the')).toBeVisible();
});

test('marks grammar problems using Harper, and offers its fix', async ({strand}) => {
  await strand.start(book({Manuscript: 'He took a apple.'}));
  await expect(strand.grammarMark).toHaveText('a');
  await strand.grammarMark.click({button: 'right'});
  await expect(strand.menuItem('an')).toBeVisible();
});

// Grammar is switched on and off from the native menu, which Playwright can't reach, so this book starts with it off.
// The spelling mark shows checking has run; the missing grammar mark, that the setting held.
test('keeps the book’s grammar setting after a restart', async ({strand}) => {
  await strand.start(book({Manuscript: 'He took a apple on teh way.'}, {settings: {grammar: false, grammarOffRules: []}}));
  await expect(strand.spellingMark).toHaveText('teh');
  await expect(strand.grammarMark).toHaveCount(0);
  await strand.typeAtEnd(' Then home.');
  await strand.save();
  expect(strand.saved().settings.grammar).toBe(false);
  await strand.restart();
  await expect(strand.spellingMark).toHaveText('teh');
  await expect(strand.grammarMark).toHaveCount(0);
});

test('removes its browser data when it closes', async ({strand}) => {
  await strand.start(book({Manuscript: 'Text.'}));
  expect(existsSync(SMOKE.dataFolder), `WebView2's data should be in ${SMOKE.dataFolder} while Strand runs`).toBe(true);
  await strand.close();
  await expect.poll(() => existsSync(SMOKE.dataFolder)).toBe(false);
});

test('refuses a damaged book, says why, and starts a new one instead', async ({strand}) => {
  await strand.start(book({Manuscript: 'Before {{Missing}} after.'}));
  await expect(strand.status).toContainText('Not opened. This project file is damaged: “Manuscript” refers to a scene that isn’t there.');
  await expect(strand.status).toContainText('Unsaved project');
  await expect(strand.page.locator('.cm-placeholder')).toBeVisible();
});
