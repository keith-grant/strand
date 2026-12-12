import {describe, expect, it} from 'vitest';
import {wordTotals, type Project} from '../model';
import {editorState, type as typeText} from './editor';
import {observe} from './observe';

describe('application-test observations', () => {
  it('reports unsynchronized edits without synchronizing, saving or changing selection/history', () => {
    const project: Project = {root: 'root', nodes: [{id: 'root', title: 'Manuscript', prose: 'Before.'}], words: [], settings: {grammar: true, grammarOffRules: []}};
    const state = typeText(editorState('Before.|'), ' After.');
    const session = {project, path: null, openId: 'root', saved: false, totals: wordTotals(project)};
    const app = {session, editor: {view: {state}}};
    const before = structuredClone(session);
    const first = observe(app), second = observe(app);
    expect(first).toEqual(second);
    expect(first.synchronized).toBe(false);
    expect(first.text).toBe('Before. After.');
    expect(first.project.nodes[0].prose).toBe('Before.');
    expect(first.path).toBeNull();
    expect(first.saved).toBe(false);
    expect(first.undoDepth).toBe(1);
    expect(app.editor.view.state).toBe(state);
    expect(session).toEqual(before);
    first.project.nodes[0].prose = 'Cannot mutate the application';
    first.totals.root.own = 999;
    expect(session).toEqual(before);
  });

  it('reads hidden scene ranges and actual application word totals without expanding the view', () => {
    const project: Project = {root: 'root', nodes: [{id: 'root', title: 'Manuscript', prose: 'Before {{node:child}} after.'}, {id: 'child', title: 'Child', prose: 'hidden text'}], words: [], settings: {grammar: true, grammarOffRules: []}};
    const state = editorState('Before [child:hidden text] after.|', ['child']);
    const snapshot = observe({session: {project, path: null, openId: 'root', saved: false, totals: wordTotals(project)}, editor: {view: {state}}});
    expect(snapshot.synchronized).toBe(true);
    expect(snapshot.scenes.map(s => s.id)).toEqual(['child']);
    expect(snapshot.totals.child.own).toBe(2);
    expect(snapshot.selection.from).toBe(state.doc.length);
  });
});
