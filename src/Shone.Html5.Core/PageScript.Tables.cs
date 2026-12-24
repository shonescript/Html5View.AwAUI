using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    private TableLists? _tables;

    private void BindTables(JsEngine engine, DomTree dom)
    {
        var tables = _tables = new TableLists(dom);
        engine.SetFunction<int, int>("__page_tableCount", tables.Count);
        engine.SetFunction<int, int, int>("__page_tableItem", tables.Item);
        engine.SetFunction<int, string, int>("__page_tableNamed", tables.Named);
        engine.SetFunction<int, bool, int>("__page_tableIndex", tables.Index);
        engine.SetFunction<int, int, bool, int>("__page_tableEdit", tables.Edit);
        engine.SetFunction<int, string, int>("__page_tablePart", tables.Part);
        engine.SetFunction<int, string, int, int>("__page_placePart", tables.PlacePart);
        engine.SetFunction<int, string, int>("__page_tableSpan", (id, name) => name == "rowspan"
            ? TableAttributes.RowSpan(dom.Attribute(id, name)) : TableAttributes.ColSpan(dom.Attribute(id, name)));
    }

    // Keys are owner handles, except ~table for tBodies. Each node can occur at most
    // once locally and once in its table. Never retain a stale snapshot on a move.
    private sealed class TableLists(DomTree dom) : IDisposable
    {
        private sealed class Members : List<int>
        {
            private Dictionary<int, int>? _positions;

            public int Position(int id)
            {
                if (Count <= 32) return IndexOf(id);
                if (_positions == null)
                {
                    _positions = new(Count);
                    for (int i = 0; i < Count; ++i) _positions.Add(this[i], i);
                }
                return _positions.GetValueOrDefault(id, -1);
            }
        }

        private Dictionary<int, Members>? _lists;

        public void Dispose()
        {
            if (_lists == null) return;
            dom.Changed -= Invalidate;
            _lists = null;
        }

        private void Invalidate(int id, DomChange change, string? name)
        {
            if (change != DomChange.Children) return;
            _lists!.Remove(id);
            if (dom.Tag(id) == "table") _lists.Remove(~id);
            else if (dom.Tag(id) is "thead" or "tbody" or "tfoot" && dom.Tag(dom.Parent(id)) == "table")
                _lists.Remove(dom.Parent(id));
        }

        private Members Read(int key)
        {
            if (_lists == null)
            {
                _lists = [];
                dom.Changed += Invalidate;
            }
            if (_lists.TryGetValue(key, out var list)) return list;
            list = [];
            if (key < 0) AddChildren(~key, "tbody");
            else if (dom.Tag(key) == "table")
            {
                // Head groups first, then direct rows interleaved with body groups, then feet.
                for (int group = 0; group < 3; group++)
                    for (int i = dom.FirstChild(key); i >= 0; i = dom.NextSibling(i))
                    {
                        string tag = dom.Tag(i);
                        if (group == 1 && tag == "tr") list.Add(i);
                        else if (group == 0 && tag == "thead" || group == 1 && tag == "tbody" || group == 2 && tag == "tfoot")
                            AddChildren(i, "tr");
                    }
            }
            else if (dom.Tag(key) == "tr") AddChildren(key, "td", "th");
            else AddChildren(key, "tr");
            _lists.Add(key, list);
            return list;

            void AddChildren(int parent, string tag, string? other = null)
            {
                for (int i = dom.FirstChild(parent); i >= 0; i = dom.NextSibling(i))
                    if (dom.Tag(i) == tag || dom.Tag(i) == other) list.Add(i);
            }
        }

        public int Count(int key) => Read(key).Count;

        public int Item(int key, int index)
        {
            var list = Read(key);
            return (uint)index < (uint)list.Count ? list[index] : -1;
        }

        public int Named(int key, string name)
        {
            if (name.Length == 0) return -1;
            int firstNamed = -1;
            foreach (int id in Read(key))
            {
                if (dom.Attribute(id, "id") == name) return id;
                if (firstNamed < 0 && dom.Attribute(id, "name") == name) firstNamed = id;
            }
            return firstNamed;
        }

        public int Index(int id, bool global)
        {
            int owner = dom.Parent(id);
            if (dom.Tag(id) is "th" or "td") return dom.Tag(owner) == "tr" ? Read(owner).Position(id) : -1;
            if (dom.Tag(owner) is "thead" or "tbody" or "tfoot")
            {
                if (!global) return Read(owner).Position(id);
                owner = dom.Parent(owner);
            }
            return dom.Tag(owner) == "table" ? Read(owner).Position(id) : -1;
        }

        // Append and delete-last need no snapshot or sibling count. In particular, building
        // a large tbody with insertRow() must not rescan every preceding row on each call.
        private int LastRow(int table, out int lastBody)
        {
            lastBody = -1;
            int middle = -1, head = -1;
            for (int i = dom.LastChild(table); i >= 0; i = dom.PreviousSibling(i))
            {
                string tag = dom.Tag(i);
                if (tag == "tr" && middle < 0) middle = i;
                if (tag == "tbody" && lastBody < 0) lastBody = i;
                if (tag is not ("tbody" or "thead" or "tfoot") || tag == "tbody" && middle >= 0 || tag == "thead" && head >= 0) continue;
                int row = LastMember(i, false);
                if (row < 0) continue;
                if (tag == "tfoot") return row;
                if (tag == "thead") head = row;
                else middle = row;
            }
            return middle >= 0 ? middle : head;
        }

        private int LastMember(int parent, bool cells)
        {
            for (int i = dom.LastChild(parent); i >= 0; i = dom.PreviousSibling(i))
                if (cells ? dom.Tag(i) is "td" or "th" : dom.Tag(i) == "tr") return i;
            return -1;
        }

        // -2 is translated to IndexSizeError in the caller's realm. Validate before allocating.
        public int Edit(int owner, int index, bool insert)
        {
            if (index < -1) return -2;
            bool cells = dom.Tag(owner) == "tr", table = dom.Tag(owner) == "table";
            int parent = owner, before = -1;
            if (index >= 0)
            {
                var list = Read(owner);
                if (index > list.Count || !insert && index == list.Count) return -2;
                if (index < list.Count) before = list[index];
                if (table && list.Count > 0) parent = dom.Parent(before >= 0 ? before : list[^1]);
            }
            if (table && parent == owner && (index < 0 || index == 0 && before < 0))
            {
                int last = LastRow(owner, out int body);
                if (!insert) before = last;
                else if (last >= 0) parent = dom.Parent(last);
                else if (body >= 0) parent = body;
                else
                {
                    int section = dom.CreateElement("tbody"), row = dom.CreateElement("tr");
                    dom.Append(section, row);
                    dom.Append(owner, section);
                    return row;
                }
            }
            if (!insert)
            {
                if (index == -1 && !table) before = LastMember(owner, cells);
                if (before >= 0) dom.Remove(before);
                return -1;
            }
            int child = dom.CreateElement(cells ? "td" : "tr");
            dom.InsertBefore(parent, child, before);
            return child;
        }

        public int Part(int table, string tag)
        {
            for (int i = dom.FirstChild(table); i >= 0; i = dom.NextSibling(i))
                if (dom.Tag(i) == tag) return i;
            return -1;
        }

        public int PlacePart(int table, string tag, int child)
        {
            // -2 creates a new part, -1 removes the current one. Check cycles before removal.
            if (child >= 0)
                for (int i = table; i >= 0; i = dom.Parent(i))
                    if (i == child) return -3;
            if (child == -2) child = dom.CreateElement(tag);
            else dom.Remove(Part(table, tag));
            if (child < 0) return -1;
            int before = -1;
            if (tag == "caption") before = dom.FirstChild(table);
            else if (tag == "thead")
            {
                for (int i = dom.FirstChild(table); i >= 0; i = dom.NextSibling(i))
                    if (dom.IsElement(i) && dom.Tag(i) is not ("caption" or "colgroup")) { before = i; break; }
            }
            else if (tag == "tbody")
            {
                for (int i = dom.LastChild(table); i >= 0; i = dom.PreviousSibling(i))
                    if (dom.Tag(i) == "tbody") { before = dom.NextSibling(i); break; }
            }
            dom.InsertBefore(table, child, before);
            return child;
        }
    }

    private const string TableBindings = """
          class DOMException extends Error {
            constructor(message = '', name = 'Error') {
              super(message);
              this.name = semanticString(name);
              this.code = exceptionCodes.get(this.name)??0;
            }
          }
          const exceptionCodes=new Map();
          for(const [index,name] of ['IndexSize','DOMStringSize','HierarchyRequest','WrongDocument','InvalidCharacter',
            'NoDataAllowed','NoModificationAllowed','NotFound','NotSupported','InUseAttribute','InvalidState','Syntax',
            'InvalidModification','Namespace','InvalidAccess','Validation','TypeMismatch','Security','Network','Abort',
            'URLMismatch','QuotaExceeded','Timeout','InvalidNodeType','DataClone'].entries()){
            exceptionCodes.set(name+'Error',index+1);
            const key=name.replace(/([a-z])([A-Z])/g,'$1_$2').replace('DOMString','DOM_String').replace('URLMismatch','URL_Mismatch').toUpperCase()+'_ERR';
            for(const target of [DOMException,DOMException.prototype])
              Object.defineProperty(target,key,{value:index+1,enumerable:true});
          }
          const tableCollections = new Map(), collectionKeys = new WeakMap();
          function collectionKey(value) {
            const key = collectionKeys.get(value);
            if (key === undefined) throw new TypeError('Expected HTMLCollection');
            return key;
          }
          class HTMLCollection {
            constructor() { throw new TypeError('Illegal constructor'); }
            get length() { return host.tableCount(collectionKey(this)); }
            item(index) {
              if (!arguments.length) throw new TypeError('Expected an index');
              return node(host.tableItem(collectionKey(this), index | 0));
            }
            namedItem(name) {
              if (!arguments.length) throw new TypeError('Expected a name');
              return node(host.tableNamed(collectionKey(this), semanticString(name)));
            }
            *[Symbol.iterator]() {
              const key = collectionKey(this);
              for (let i = 0, id; (id = host.tableItem(key, i)) >= 0; i++) yield node(id);
            }
          }
          function tableLookup(key, name) {
            if (String(name >>> 0) === name && name !== '4294967295') return host.tableItem(key, name | 0);
            return host.tableNamed(key, name);
          }
          function tableCollection(key) {
            let list = tableCollections.get(key);
            if (!list) {
              list = new Proxy(Object.create(HTMLCollection.prototype), {
                get(target, name, receiver) {
                  if (typeof name !== 'string' || name in target) return Reflect.get(target, name, receiver);
                  const id = tableLookup(key, name);
                  return id < 0 ? undefined : node(id);
                },
                has(target, name) { return name in target || typeof name === 'string' && tableLookup(key, name) >= 0; },
                set(target, name, value) {
                  if (typeof name === 'string' && (String(name >>> 0) === name || tableLookup(key, name) >= 0)) return false;
                  return Reflect.set(target, name, value);
                }
              });
              collectionKeys.set(list, key);
              tableCollections.set(key, list);
            }
            return list;
          }
          function editMember(owner, type, index, insert) {
            const id = semanticReceiver(owner, type);
            const child = host.tableEdit(id, index | 0, insert);
            if (child === -2) throw new DOMException('Invalid table index', 'IndexSizeError');
            if (insert) return node(child);
          }
          function tablePart(table, tag, create) {
            const id = semanticReceiver(table, HTMLTableElement);
            const current = tag === 'tbody' ? -1 : host.tablePart(id, tag);
            return node(current < 0 && create ? host.placePart(id, tag, -2) : current);
          }
          function replacePart(table, tag, value) {
            const id = semanticReceiver(table, HTMLTableElement);
            const part = value == null ? -1 : semanticReceiver(value,
              tag === 'caption' ? HTMLTableCaptionElement : HTMLTableSectionElement);
            if (part >= 0 && host.tag(part) !== tag || host.placePart(id, tag, part) === -3)
              throw new DOMException('Invalid table child', 'HierarchyRequestError');
          }
          class HTMLTableElement extends HTMLElement {
            get caption() { return tablePart(this, 'caption', false); }
            set caption(value) { replacePart(this, 'caption', value); }
            createCaption() { return tablePart(this, 'caption', true); }
            deleteCaption() { replacePart(this, 'caption', null); }
            get tHead() { return tablePart(this, 'thead', false); }
            set tHead(value) { replacePart(this, 'thead', value); }
            createTHead() { return tablePart(this, 'thead', true); }
            deleteTHead() { replacePart(this, 'thead', null); }
            get tFoot() { return tablePart(this, 'tfoot', false); }
            set tFoot(value) { replacePart(this, 'tfoot', value); }
            createTFoot() { return tablePart(this, 'tfoot', true); }
            deleteTFoot() { replacePart(this, 'tfoot', null); }
            createTBody() { return tablePart(this, 'tbody', true); }
            get tBodies() { return tableCollection(~semanticReceiver(this, HTMLTableElement)); }
            get rows() { return tableCollection(semanticReceiver(this, HTMLTableElement)); }
            insertRow(index = -1) { return editMember(this, HTMLTableElement, index, true); }
            deleteRow(index) {
              if (!arguments.length) throw new TypeError('Expected an index');
              editMember(this, HTMLTableElement, index, false);
            }
          }
          class HTMLTableSectionElement extends HTMLElement {
            get rows() { return tableCollection(semanticReceiver(this, HTMLTableSectionElement)); }
            insertRow(index = -1) { return editMember(this, HTMLTableSectionElement, index, true); }
            deleteRow(index) {
              if (!arguments.length) throw new TypeError('Expected an index');
              editMember(this, HTMLTableSectionElement, index, false);
            }
          }
          class HTMLTableRowElement extends HTMLElement {
            get cells() { return tableCollection(semanticReceiver(this, HTMLTableRowElement)); }
            get rowIndex() { return host.tableIndex(semanticReceiver(this, HTMLTableRowElement), true); }
            get sectionRowIndex() { return host.tableIndex(semanticReceiver(this, HTMLTableRowElement), false); }
            insertCell(index = -1) { return editMember(this, HTMLTableRowElement, index, true); }
            deleteCell(index) {
              if (!arguments.length) throw new TypeError('Expected an index');
              editMember(this, HTMLTableRowElement, index, false);
            }
          }
          class HTMLTableCellElement extends HTMLElement {
            get cellIndex() { return host.tableIndex(semanticReceiver(this, HTMLTableCellElement), false); }
          }
          class HTMLTableCaptionElement extends HTMLElement {}
          class HTMLTableColElement extends HTMLElement {}
          Object.assign(semanticTypes, {
            table: HTMLTableElement, caption: HTMLTableCaptionElement, colgroup: HTMLTableColElement, col: HTMLTableColElement,
            thead: HTMLTableSectionElement, tbody: HTMLTableSectionElement, tfoot: HTMLTableSectionElement,
            tr: HTMLTableRowElement, th: HTMLTableCellElement, td: HTMLTableCellElement
          });
          for (const type of [DOMException, HTMLCollection, HTMLTableElement, HTMLTableCaptionElement, HTMLTableColElement,
            HTMLTableSectionElement, HTMLTableRowElement, HTMLTableCellElement])
            Object.defineProperty(globalThis, type.name, { value: type, writable: true, configurable: true });
          for (const [type, prop] of [[HTMLTableColElement, 'span'], [HTMLTableCellElement, 'colSpan'], [HTMLTableCellElement, 'rowSpan']]) {
            const attr = prop.toLowerCase();
            semanticProperty(type, prop, id => host.tableSpan(id, attr), (id, value) => {
              const n = value >>> 0;
              // Preserve raw zero and oversized positive values; the getter applies HTML limits.
              host.setAttr(id, attr, String(n > 2147483647 ? 1 : n));
            });
          }
          semanticKeywordAttribute(HTMLTableCellElement, 'scope', 'scope', ['row','col','rowgroup','colgroup'], '');
          semanticProperty(HTMLTableCellElement, 'noWrap', id => host.attr(id, 'nowrap') !== null,
            (id, value) => host.setAttr(id, 'nowrap', value ? '' : null));
          for (const [type, names] of [
            [HTMLTableElement, ['align','border','cellPadding','cellSpacing','frame','rules','summary','width']],
            [HTMLTableCaptionElement, ['align']], [HTMLTableColElement, ['align','vAlign','width']],
            [HTMLTableSectionElement, ['align','vAlign']], [HTMLTableRowElement, ['align','vAlign']],
            [HTMLTableCellElement, ['headers','abbr','axis','align','height','vAlign','width']]
          ]) for (const prop of names) semanticStringAttribute(type, prop, prop.toLowerCase());
          for (const type of [HTMLTableColElement, HTMLTableSectionElement, HTMLTableRowElement, HTMLTableCellElement]) {
            semanticStringAttribute(type, 'ch', 'char');
            semanticStringAttribute(type, 'chOff', 'charoff');
          }
          for (const type of [HTMLTableElement, HTMLTableRowElement, HTMLTableCellElement])
            semanticProperty(type, 'bgColor', id => host.attr(id, 'bgcolor') ?? '',
              (id, value) => host.setAttr(id, 'bgcolor', value === null ? '' : semanticString(value)));
        """;
}
