/* Application-test builds only. Observations are detached data, never commands. */
import {redoDepth, undoDepth} from '@codemirror/commands';
import type {EditorState} from '@codemirror/state';
import {expand} from '../editor/markers';
import {scenesField} from '../editor/scenes';
import type {Session} from '../session';

type ObservedApp = {
  session: Pick<Session, 'project' | 'path' | 'openId' | 'saved' | 'totals'>;
  editor: {view: {state: EditorState}};
};

export function observe(app: ObservedApp) {
  const {session} = app, state = app.editor.view.state, text = state.doc.toString();
  return structuredClone({
    project: session.project,
    path: session.path,
    saved: session.saved,
    openId: session.openId,
    text,
    selection: {from: state.selection.main.from, to: state.selection.main.to},
    scenes: state.field(scenesField).scenes,
    totals: Object.fromEntries(session.totals),
    undoDepth: undoDepth(state), redoDepth: redoDepth(state),
    // Ordinary typing updates the model on the app's normal 400 ms timer. Tests
    // may wait for that update; observing must not cause it (or trigger a save).
    synchronized: expand(session.project, session.openId) === text,
  });
}

export function installObservation(app: ObservedApp) {
  Object.defineProperty(window, '__strandSnapshot', {value: () => observe(app)});
}
