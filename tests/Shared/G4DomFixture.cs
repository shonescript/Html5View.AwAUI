namespace Shone.Html5;

internal static class G4DomFixture
{
    internal const string Html = """
        <table id="ledger"><caption>Ledger</caption><colgroup><col span="2"></colgroup>
        <thead><tr id="labels"><th scope="COL" colspan="2">Month</th></tr></thead>
        <tbody id="spring"><tr id="april"><td rowspan="0">4</td><td>A</td></tr></tbody>
        <tfoot><tr id="totals"><td>Total</td></tr></tfoot></table>
        """;

    internal const string Script = """
        (() => {
          function check(value, label) { if (!value) throw new Error(label); }
          function rejects(action, name) {
            try { action(); } catch (error) {
              check(error.name === name && (name === 'TypeError' ? error instanceof TypeError : error instanceof DOMException),
                'expected ' + name + ', got ' + error.name);
              return;
            }
            throw new Error('missing ' + name);
          }
          const make = tag => document.createElement(tag);
          try {
            const t = document.getElementById('ledger'), rows = t.rows, bodies = t.tBodies;
            const head = t.tHead, foot = t.tFoot, cap = t.caption, body = bodies[0], local = body.rows;
            const april = rows[1], cells = april.cells, first = cells[0], label = rows[0].cells[0];
            const group = t.querySelector('colgroup'), col = group.firstElementChild;
            check(t instanceof HTMLTableElement && cap instanceof HTMLTableCaptionElement &&
              group instanceof HTMLTableColElement && col instanceof HTMLTableColElement &&
              head instanceof HTMLTableSectionElement && april instanceof HTMLTableRowElement &&
              first instanceof HTMLTableCellElement && label instanceof HTMLTableCellElement, 'table interfaces');
            check(rows instanceof HTMLCollection && t.rows === rows && bodies === t.tBodies && body.rows === local &&
              cells === april.cells && rows.length === 3 && rows.item(1) === local[0] && rows.april === april &&
              rows.item(3) === null && rows[3] === undefined && rows.namedItem('') === null, 'collection identity');
            check(label.scope === 'col' && label.colSpan === 2 && first.rowSpan === 0 && col.span === 2, 'initial reflection');
            first.colSpan = 0;
            first.rowSpan = 90000;
            col.span = 1250;
            check(first.colSpan === 1 && first.rowSpan === 65534 && col.span === 1000 &&
              first.getAttribute('colspan') === '0' && first.getAttribute('rowspan') === '90000' && col.getAttribute('span') === '1250', 'span clamps');
            first.setAttribute('rowspan', '-00');
            first.setAttribute('colspan', '99999999999999999999');
            check(first.rowSpan === 0 && first.colSpan === 1000, 'negative zero and overflow');
            first.setAttribute('colspan', '  +023tail');
            first.setAttribute('rowspan', '-7');
            label.scope = 'bogus';
            first.headers = 'quarter';
            first.abbr = 'four';
            check(first.colSpan === 23 && first.rowSpan === 1 && label.scope === '' && label.getAttribute('scope') === 'bogus' &&
              first.getAttribute('headers') === 'quarter' && first.abbr === 'four', 'attribute parsing');
            first.rowSpan = 0;
            first.colSpan = -1;
            check(first.getAttribute('rowspan') === '0' && first.colSpan === 1, 'unsigned reflection');
            const summer = t.createTBody(), june = summer.insertRow();
            check(bodies.length === 2 && bodies[1] === summer && summer.nextElementSibling === foot &&
              rows[2] === june && june.rowIndex === 2 && june.sectionRowIndex === 0, 'body insertion');
            const earlier = t.insertRow(1), last = t.insertRow();
            check(earlier.parentNode === body && local[0] === earlier && april.sectionRowIndex === 1 &&
              last.parentNode === foot && last.rowIndex === 5, 'global insertion across sections');
            t.deleteRow(-1);
            body.deleteRow(0);
            check(last.rowIndex === -1 && last.sectionRowIndex === -1 && !earlier.isConnected && rows[1] === april, 'row deletion');
            const inserted = april.insertCell(1);
            inserted.setAttribute('name', 'key');
            check(inserted.tagName === 'TD' && inserted.cellIndex === 1 && cells.namedItem('key') === inserted && cells.length === 3, 'cell insertion');
            inserted.removeAttribute('name');
            june.appendChild(inserted);
            check(cells.namedItem('key') === null && inserted.cellIndex === 0 && cells.length === 2, 'move cell');
            june.deleteCell(-1);
            check(inserted.cellIndex === -1 && june.cells.length === 0, 'cell deletion');
            const inner = first.appendChild(make('table')), nested = inner.insertRow();
            check(inner.tBodies.length === 1 && nested.parentNode === inner.tBodies[0] && rows.length === 4, 'nested table isolation');
            t.insertBefore(foot, head);
            t.appendChild(head);
            check(rows[0].id === 'labels' && rows[3].id === 'totals' && rows[1] === april, 'logical order vs DOM order');
            body.remove();
            check(april.rowIndex === -1 && april.sectionRowIndex === 0 && local.length === 1 && bodies.length === 1 && rows.length === 3, 'detach body');
            summer.appendChild(april);
            april.id = 'moved';
            check(local.length === 0 && rows.april === undefined && rows.namedItem('moved') === april && april.rowIndex === 2, 'move and rename');
            check(t.createCaption() === cap && t.createTHead() === head && t.createTFoot() === foot, 'idempotent creation');
            rejects(() => { t.tHead = foot; }, 'HierarchyRequestError');
            rejects(() => { t.caption = head; }, 'TypeError');
            rejects(() => t.insertRow(-2), 'IndexSizeError');
            rejects(() => t.deleteRow(rows.length), 'IndexSizeError');
            rejects(() => summer.insertRow(3), 'IndexSizeError');
            rejects(() => april.deleteCell(2), 'IndexSizeError');
            rejects(() => april.insertCell(-2), 'IndexSizeError');
            rejects(() => t.deleteRow(), 'TypeError');
            rejects(() => HTMLTableElement.prototype.insertRow.call(april), 'TypeError');
            check(t.tHead === head && t.caption === cap && rows.length === 4 && cells.length === 2, 'rejected operations are atomic');
            t.deleteCaption();
            t.deleteTHead();
            t.tFoot = null;
            check(!cap.isConnected && t.caption === null && t.tHead === null && t.tFoot === null && rows.length === 2, 'part removal');
            t.caption = cap;
            const replacement = t.createTHead();
            t.tFoot = foot;
            check(t.firstChild === cap && replacement.previousElementSibling === group && t.lastChild === foot, 'part placement');
            summer.innerHTML = '<tr><td>X</td><th>Y</th></tr>';
            check(rows.length === 2 && rows[0].cells.length === 2 && april.rowIndex === -1 && !nested.isConnected, 'live after innerHTML');
            const empty = make('table');
            empty.deleteRow(-1);
            empty.createTBody();
            const tail = empty.createTBody(), r = empty.insertRow(0);
            check(r.parentNode === tail && r.rowIndex === 0 && r.insertCell().cellIndex === 0, 'empty table last body');
            const direct = empty.appendChild(make('tr'));
            direct.appendChild(make('span'));
            const th = direct.appendChild(make('th'));
            empty.createTHead().insertRow();
            check(direct.sectionRowIndex === 2 && direct.rowIndex === 2 && direct.cells.length === 1 &&
              th.cellIndex === 0 && Array.from(empty.rows)[2] === direct && 2 in empty.rows, 'direct rows and cells');
            empty.deleteRow(2);
            check(!direct.parentNode && direct.rowIndex === -1 && !(2 in empty.rows), 'indexed direct deletion');
            const many = make('tbody');
            for (let i = 0; i < 48; ++i) many.insertRow();
            const tracked = many.rows[38];
            check(tracked.sectionRowIndex === 38, 'large collection index');
            many.deleteRow(1);
            check(tracked.sectionRowIndex === 37 && many.rows[37] === tracked, 'large collection invalidation');
            return 'ok';
          } catch (error) { return 'table DOM: ' + error.name + ': ' + error.message; }
        })()
        """;
}
