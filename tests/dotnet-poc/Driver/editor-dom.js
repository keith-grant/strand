// Read-only DOM observations. No application globals, CodeMirror internals or synthetic input.
// Geometry is ported from tests/acceptance/strand.ts. All POC documents fit the viewport.
({ action, from, to, scene, edge }) => {
    const content = document.querySelector('.cm-content');
    if (!content) throw Error('No editor');
    if (content.querySelector('.cm-gap')) throw Error('POC observation requires the whole short document to be rendered');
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
    // Map DOM Selection endpoints to the same full document offsets checked by the old driver.
    // Each displayed boundary represents its existing marker string; widget labels are not prose.
    const offsets = new Map(), seen = new Set();
    let doc = '';
    const visit = n => {
        if (n.nodeType === Node.TEXT_NODE) {
            offsets.set(n, Array.from({ length: n.data.length + 1 }, (_, i) => doc.length + i));
            doc += n.data;
        } else if (n.nodeType === Node.ELEMENT_NODE) {
            if (n.matches('[contenteditable="false"]')) {
                const id = n.getAttribute('data-scene');
                if (id) {
                    doc += String.fromCharCode(seen.has(id) ? 0xe001 : 0xe000) + id + String.fromCharCode(0xe002);
                    seen.add(id);
                }
                return;
            }
            const positions = [doc.length];
            for (const child of n.childNodes) { visit(child); positions.push(doc.length); }
            offsets.set(n, positions);
        }
    };
    const starts = [];
    for (const [i, line] of lines.entries()) {
        if (i) doc += '\n';
        starts.push(doc.length);
        visit(line);
    }
    offsets.set(content, [...starts, doc.length]);
    const selection = document.getSelection();
    const a = offsets.get(selection?.anchorNode)?.[selection.anchorOffset];
    const b = offsets.get(selection?.focusNode)?.[selection.focusOffset];
    return { doc, visible, from: a === undefined || b === undefined ? -1 : Math.min(a, b), to: a === undefined || b === undefined ? -1 : Math.max(a, b) };
}
