import {describe, expect, it} from 'vitest';
import {KEYS, codeMirrorKey, isKey} from './keys';

const press = (key: string, mods: {ctrl?: boolean; shift?: boolean; alt?: boolean} = {}) =>
  ({key, ctrlKey: !!mods.ctrl, shiftKey: !!mods.shift, altKey: !!mods.alt, metaKey: false}) as KeyboardEvent;

describe('codeMirrorKey', () => {
  it('writes keys in CodeMirror’s notation', () => {
    expect(codeMirrorKey(KEYS.newScene)).toBe('Mod-Shift-e');
    expect(codeMirrorKey(KEYS.split)).toBe('Mod-Shift-Enter');
    expect(codeMirrorKey(KEYS.save)).toBe('Mod-s');
  });
});

describe('isKey', () => {
  it('matches the key with exactly its modifiers', () => {
    expect(isKey(press('s', {ctrl: true}), KEYS.save)).toBe(true);
    expect(isKey(press('S', {ctrl: true, shift: true}), KEYS.saveAs)).toBe(true);
    expect(isKey(press('S', {ctrl: true, shift: true}), KEYS.save)).toBe(false);
    expect(isKey(press('s', {ctrl: true}), KEYS.saveAs)).toBe(false);
    expect(isKey(press('s'), KEYS.save)).toBe(false);
    expect(isKey(press('o', {ctrl: true, alt: true}), KEYS.open)).toBe(false);
  });
});
