// Read-only hit testing. All input is sent through Playwright's mouse and keyboard.
// Geometry retains the original acceptance driver's selection and boundary interactions.
({ action, from, to, scene, edge }) => {
    const content = document.querySelector('.cm-content');
    if (!content) throw Error('No editor');
    if (content.querySelector('.cm-gap')) throw Error('Hit testing requires the whole short scenario document to be rendered');
    const lines = [...content.querySelectorAll('.cm-line')];
    const pieces = [];
    let visible = '';
    for (const [i, line] of lines.entries()) {
        if (i) visible += '\n';
        const walk = document.createTreeWalker(line, NodeFilter.SHOW_TEXT);
        for (let n = walk.nextNode(); n; n = walk.nextNode()) {
            if (!n.data || n.parentElement.closest('[contenteditable="false"]')) continue;
            pieces.push({ node: n, start: visible.length });
            visible += n.data;
        }
    }
    const point = (node, offset, side) => {
        const range = document.createRange();
        range.setStart(node, offset);
        range.setEnd(node, offset + 1);
        const r = range.getBoundingClientRect();
        return { x: side === 'before' ? r.left + r.width / 4 : r.right - r.width / 4, y: r.top + r.height / 2 };
    };
    if (action === 'points') {
        for (const s of new Set([from, to])) {
            if (!s || visible.split(s).length !== 2) throw Error(`Expected unique visible text: ${s}; shown: ${visible}`);
        }
        const a = visible.indexOf(from), b = visible.indexOf(to) + to.length - 1;
        if (b < a) throw Error('Selection endpoints are reversed');
        const at = (i, side) => {
            const p = pieces.find(p => p.start <= i && i < p.start + p.node.data.length);
            if (!p) throw Error('Endpoint is a line break');
            return point(p.node, i - p.start, side);
        };
        return [at(a, 'before'), at(b, 'after')];
    }
    if (action === 'boundary') {
        const marks = content.querySelectorAll(`[data-scene="${CSS.escape(scene)}"]`);
        if (marks.length !== 2) throw Error('Expected two visible scene boundaries');
        const mark = marks[edge === 'start' ? 0 : 1], line = mark.closest('.cm-line');
        const follows = (a, b) => !!(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);
        const widgets = [...line.querySelectorAll('[contenteditable="false"]')].filter(w => !w.parentElement.closest('[contenteditable="false"]'));
        const texts = pieces.map(p => p.node).filter(n => line.contains(n));
        const node = edge === 'start' ? texts.find(t => follows(mark, t)) : texts.findLast(t => follows(t, mark));
        if (!node) throw Error('No text beside this boundary');
        const steps = widgets.filter(w => w !== mark && (edge === 'start' ? follows(mark, w) && follows(w, node) : follows(node, w) && follows(w, mark))).length;
        return { at: point(node, edge === 'start' ? 0 : node.data.length - 1, edge === 'start' ? 'before' : 'after'), steps };
    }
    throw Error(`Unknown hit-testing action: ${action}`);
}
