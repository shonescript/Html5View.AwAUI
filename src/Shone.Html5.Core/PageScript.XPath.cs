using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.XPath;
using Jaunt;

namespace Shone.Html5;

internal sealed partial class PageScript
{
    // Navigate the existing tree. Every clone shares the same per-evaluation traversal budget.
    private sealed class XPathContext(DomTree tree)
    {
        internal readonly DomTree Tree = tree;
        internal readonly NameTable Names = new();
        private int _steps = 1_000_000, _characters = 8 << 20;
        internal void Charge(int characters = 0)
        {
            if (--_steps < 0 || (_characters -= characters) < 0)
                throw new InvalidOperationException("XPath work limit exceeded.");
        }
    }

    private sealed class DomNavigator : XPathNavigator
    {
        private readonly XPathContext _context;
        internal int Id { get; private set; }
        internal int AttributeIndex { get; private set; }
        internal DomNavigator(XPathContext context, int id, int attributeIndex = -1)
        {
            _context = context;
            Id = id;
            AttributeIndex = attributeIndex;
        }

        private DomTree Tree => _context.Tree;
        public override XmlNameTable NameTable => _context.Names;
        public override string BaseURI => "";
        public override bool IsEmptyElement => NodeType == XPathNodeType.Element && Tree.FirstChild(Id) < 0;
        public override XPathNodeType NodeType => AttributeIndex >= 0 ? XPathNodeType.Attribute : Tree.Tag(Id) switch
        {
            "#text" => XPathNodeType.Text, "#comment" => XPathNodeType.Comment,
            "#document" or "#document-fragment" => XPathNodeType.Root,
            _ => XPathNodeType.Element
        };

        public override string Name => NameTable.Add(NodeType switch
        {
            XPathNodeType.Attribute => Tree.AttributeName(Id, AttributeIndex),
            XPathNodeType.Element => Tree.ExactCase(Id) ? Tree.QualifiedTag(Id) : Tree.Tag(Id),
            _ => ""
        });
        public override string LocalName => NameTable.Add(Name[(Name.IndexOf(':') + 1)..]);
        public override string Prefix
        {
            get
            {
                string name = Name;
                int split = name.IndexOf(':');
                return split > 0 ? NameTable.Add(name[..split]) : "";
            }
        }
        public override string NamespaceURI => NameTable.Add(NodeType switch
        {
            XPathNodeType.Attribute => Tree.AttributeNamespace(Id, Name) ?? "",
            XPathNodeType.Element when Tree.ExactCase(Id) => Tree.NamespaceOf(Id) ?? "",
            _ => ""
        });
        public override string Value
        {
            get
            {
                string value = AttributeIndex < 0 ? Tree.TextContent(Id) : Tree.Attribute(Id, Name) ?? "";
                _context.Charge(value.Length);
                return value;
            }
        }

        public override XPathNavigator Clone() => new DomNavigator(_context, Id, AttributeIndex);
        public override bool IsSamePosition(XPathNavigator other) =>
            other is DomNavigator n && n._context == _context && n.Id == Id && n.AttributeIndex == AttributeIndex;
        public override bool MoveTo(XPathNavigator other) =>
            other is DomNavigator n && n._context == _context && Move(n.Id, n.AttributeIndex);
        private bool Move(int target, int index = -1)
        {
            _context.Charge();
            if (target < 0) return false;
            Id = target;
            AttributeIndex = index;
            return true;
        }

        private bool AttributeAt(int index)
        {
            if (!Tree.IsElement(Id)) return false;
            for (; index < Tree.AttributeCount(Id); index++)
            {
                string name = Tree.AttributeName(Id, index);
                if (name != "xmlns" && !name.StartsWith("xmlns:", StringComparison.Ordinal)) return Move(Id, index);
            }
            return false;
        }
        public override bool MoveToFirstAttribute() => AttributeIndex < 0 && AttributeAt(0);
        public override bool MoveToNextAttribute() => AttributeIndex >= 0 && AttributeAt(AttributeIndex + 1);
        public override bool MoveToFirstNamespace(XPathNamespaceScope scope) => false;
        public override bool MoveToNextNamespace(XPathNamespaceScope scope) => false;
        public override bool MoveToParent() => Move(AttributeIndex >= 0 ? Id : Tree.Parent(Id));
        public override bool MoveToFirstChild() => AttributeIndex < 0 && Forward(Tree.FirstChild(Id));
        public override bool MoveToNext() => AttributeIndex < 0 && Forward(Tree.NextSibling(Id));
        private bool Forward(int id) => Move(Tree.Tag(id) == "#doctype" ? Tree.NextSibling(id) : id);
        public override bool MoveToPrevious()
        {
            if (AttributeIndex >= 0) return false;
            int id = Tree.PreviousSibling(Id);
            return Move(Tree.Tag(id) == "#doctype" ? Tree.PreviousSibling(id) : id);
        }
        public override bool MoveToId(string id) => Move(Tree.ScopedId(RootId(), id));
        private int RootId()
        {
            int root = Id;
            while (Tree.Parent(root) >= 0) root = Tree.Parent(root);
            return root;
        }
    }

    private static void BindXPath(JsEngine engine, DomTree dom)
    {
        engine.SetFunction("__page_xpath", (ref JsCallContext c) =>
        {
            string query = c.GetString(0)!;
            int root = c.GetInt32(1), type = c.GetInt32(2);
            if (query.Length > 2048 || c.ArgumentCount > 67 || (uint)root >= (uint)dom.Count)
                throw c.TypeError("XPath input limit exceeded.");
            var context = new XPathContext(dom);
            var resolver = new XmlNamespaceManager(context.Names);
            for (int i = 3; i + 1 < c.ArgumentCount; i += 2)
                resolver.AddNamespace(c.GetString(i)!, c.GetString(i + 1)!);
            var expression = XPathExpression.Compile(type switch
            {
                1 => $"number({query})", 2 => $"string({query})", 3 => $"boolean({query})", _ => query
            }, resolver);
            if (type < 0) return default;
            var navigator = new DomNavigator(context, root);
            object value = navigator.Evaluate(expression);
            if (value is double number) return number;
            if (value is string text) return text;
            if (value is bool boolean) return boolean;
            var iterator = (XPathNodeIterator)value;
            var ids = new List<JsValue>();
            while (iterator.MoveNext())
            {
                if (ids.Count >= 65536) throw c.TypeError("XPath result limit exceeded.");
                var match = (DomNavigator)iterator.Current!;
                ids.Add(match.Id);
                ids.Add(match.AttributeIndex);
                if (type is 8 or 9) break;
            }
            return c.CreateArray(CollectionsMarshal.AsSpan(ids));
        });
    }

    private const string XPathBindings = """
          function namespaceElement(context){
            if(context instanceof Document)return context.documentElement;
            if(context instanceof Attr)return context.ownerElement;
            return context instanceof Element?context:context.parentElement;
          }
          Node.prototype.lookupNamespaceURI=function(prefix){
            prefix=prefix==null||prefix===''?null:String(prefix);
            if(prefix==='xml')return xmlNS;
            if(prefix==='xmlns')return xmlnsNS;
            for(let el=namespaceElement(this);el;el=el.parentElement){
              if(el.namespaceURI&&(el.prefix??null)===prefix)return el.namespaceURI;
              const value=el.getAttribute(prefix?'xmlns:'+prefix:'xmlns');
              if(value!==null)return value||null;
            }
            return null;
          };
          Node.prototype.lookupPrefix=function(uri){
            if(uri==null||uri==='')return null;
            uri=String(uri);
            if(uri===xmlNS)return 'xml';
            if(uri===xmlnsNS)return 'xmlns';
            for(let el=namespaceElement(this);el;el=el.parentElement){
              if(el.prefix&&el.namespaceURI===uri&&this.lookupNamespaceURI(el.prefix)===uri)return el.prefix;
              for(let i=0;i<el.attributes.length;i++){
                const attr=el.attributes.item(i);
                if(attr.name.startsWith('xmlns:')&&attr.value===uri&&this.lookupNamespaceURI(attr.name.slice(6))===uri)
                  return attr.name.slice(6);
              }
            }
            return null;
          };
          Node.prototype.isDefaultNamespace=function(uri){return this.lookupNamespaceURI(null)===(uri==null||uri===''?null:String(uri))};
          const xpathKinds={ANY_TYPE:0,NUMBER_TYPE:1,STRING_TYPE:2,BOOLEAN_TYPE:3,UNORDERED_NODE_ITERATOR_TYPE:4,
            ORDERED_NODE_ITERATOR_TYPE:5,UNORDERED_NODE_SNAPSHOT_TYPE:6,ORDERED_NODE_SNAPSHOT_TYPE:7,
            ANY_UNORDERED_NODE_TYPE:8,FIRST_ORDERED_NODE_TYPE:9};
          class XPathResult {
            constructor(){throw new TypeError('Illegal constructor')}
            _read(a,b=a){
              if(this.resultType!==a&&this.resultType!==b)throw new TypeError('Incorrect XPath result type');
              return this._value;
            }
            get numberValue(){return this._read(1)}
            get stringValue(){return this._read(2)}
            get booleanValue(){return this._read(3)}
            get singleNodeValue(){return this._read(8,9)[0]??null}
            get snapshotLength(){return this._read(6,7).length}
            snapshotItem(i){return this._read(6,7)[i>>>0]??null}
            get invalidIteratorState(){return (this.resultType===4||this.resultType===5)&&this._revision!==host.queryRevision()}
            iterateNext(){
              if(this.invalidIteratorState)throw new DOMException('Tree changed','InvalidStateError');
              return this._read(4,5)[this._index++]??null;
            }
          }
          Object.assign(XPathResult,xpathKinds);Object.assign(XPathResult.prototype,xpathKinds);
          function xpathNamespaces(query,resolver){
            if(query.length>2048)throw new RangeError('XPath expression too long');
            const args=[],seen=new Set();
            for(const m of query.replace(/"[^"]*"|'[^']*'/g,'').matchAll(/([A-Za-z_][\w.-]*):(?!:)/g)){
              const key=m[1];
              if(seen.has(key)||key==='xml')continue;
              const uri=typeof resolver==='function'?resolver(key):resolver?.lookupNamespaceURI(key);
              if(!uri)throw new DOMException('Unknown namespace','NamespaceError');
              seen.add(key);args.push(key,String(uri));
            }
            return args;
          }
          class XPathExpression {
            constructor(source,resolver){
              this._source=semanticString(source);
              this._ns=xpathNamespaces(this._source,resolver);
              try{host.xpath(this._source,0,-1,...this._ns)}
              catch{throw new DOMException('Invalid XPath expression','SyntaxError')}
            }
            evaluate(context,type=0,result=null){
              type>>>=0;if(type>9)throw new TypeError('Unknown XPath result type');
              let value=host.xpath(this._source,idOf(context),type,...this._ns);
              if(!type)type=typeof value==='number'?1:typeof value==='string'?2:typeof value==='boolean'?3:4;
              if(type>=4){
                if(!Array.isArray(value))throw new TypeError('Expected XPath nodes');
                const list=[];
                for(let i=0;i<value.length;i+=2){
                  const el=node(value[i]),attr=value[i+1];
                  list.push(attr<0?el:el.attributes.item(attr));
                }
                value=list;
              }
              return Object.assign(Object.create(XPathResult.prototype),{resultType:type,_value:value,_index:0,_revision:host.queryRevision()});
            }
          }
          class XPathEvaluator {
            createExpression(query,resolver=null){return new XPathExpression(query,resolver)}
            createNSResolver(context){return context}
            evaluate(query,context,resolver=null,type=0,result=null){return this.createExpression(query,resolver).evaluate(context,type,result)}
          }
          for(const method of ['createExpression','createNSResolver','evaluate'])Document.prototype[method]=XPathEvaluator.prototype[method];
          Object.assign(globalThis,{XPathResult,XPathExpression,XPathEvaluator});
        """;
}
