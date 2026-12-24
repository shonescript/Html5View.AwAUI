using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    // Exercise the same contract at parser, host and frame entry in Jaunt.
    // These paths do not establish cross-engine compatibility.
    private static void DomApiCases()
    {
        Case("H-0042[3]", AttributeIdentity);
        Case("H-0043[3]", AttributeNameAndNamespace);
        Case("H-0044[3]", AttributeErrors);
        Case("H-0045", CanvasPlainWidth);
        Case("H-0135[1]", WrapSetter);
        Case("H-0217[1]", EmptyDeclaration);
        Case("H-0218[1]", FrameworkStyle);
        Case("H-0219[1]", StyleAliases);
        Case("H-0285[1]", Equality);
        Case("H-0438[3]", AttributeNamespace);
        Case("H-0439[3]", SvgHref);
        Case("H-0440[3]", AdjacentMarkup);
        Case("H-0441[3]", InvalidAdjacent);
        Case("H-0442[3]", MoveSiblings);
        Case("H-0443[3]", CharacterEdits);
    }

    private static void DomProbe(string markup, string assertions)
    {
        for (int phase = 1; phase <= 3; phase++) RunDomProbe(phase, markup, assertions);
    }

    private static void RunDomProbe(int entry, string markup, string assertions)
    {
        const string init = """
            const check=(value,why)=>{if(!value)throw Error(why)};
            const expect=(name,op)=>{
              try {op()} catch(e) {
                check(e.name===name && (name==='TypeError'||e instanceof DOMException),String(e));return;
              }
              throw Error('missing '+name);
            };
            const el=name=>document.createElement(name);
            """;
        string body = "(()=>{" + assertions + "\ndocument.querySelector('output').textContent='done';})();";
        string start = entry switch { 1 => body, 2 => "", _ => "requestAnimationFrame(()=>{" + body + "});" };
        using var page = HtmlDocument.ParseTrusted("<!doctype html><output id=status>pending</output>" + markup +
            "<script>" + init + start + "</script>");
        page.Layout(new TestTextEngine(), new Size(350, 210));
        if (entry != 1) Require(page.GetText("status") == "pending", "ran before scheduled entry");
        if (entry == 2) page.Evaluate(body);
        if (entry == 3) page.AdvanceFrame(25);
        Require(page.GetText("status") == "done", $"DOM probe failed at entry {entry}");
    }

    private static void WrapSetter() => DomProbe("<section></section>", """
        const p=Element.prototype, key='innerHTML', descriptor=Object.getOwnPropertyDescriptor(p,key);
        const host=document.querySelector('section'), other=el('aside');
        let writes=0;
        Object.defineProperty(p,key,{...descriptor,set(v){writes++;descriptor.set.call(this,'<em>'+v+'</em>')}});
        host.innerHTML='open';other.innerHTML='closed';
        check(descriptor.configurable && host.innerHTML==='<em>open</em>' && other.firstChild.textContent==='closed','wrapper');
        Object.defineProperty(p,key,descriptor);host.innerHTML='bare';
        check(writes===2 && host.innerHTML==='bare','restore');
        """);

    private static void EmptyDeclaration() => DomProbe("", """
        const target=el('article'), decl=target.style;
        for(const key of 'display width height verticalAlign paddingLeft padding-left backgroundColor borderTopLeftRadius gridTemplateColumns flex cssFloat columnCount offsetPath WebkitTransform webkitTransform MozTransformOrigin msTransform OTransform WebkitUserSelect cssText setProperty'.split(' '))
          check(key in decl,'missing '+key);
        for(const key of ['Width','paddingleft','undefined','unknownRule','WebkitUnknown','WebkitWidth','--tone'])
          check(!(key in decl),'unexpected '+key);
        check(!decl.width && decl.cssText==='' && decl.length===0 && !target.hasAttribute('style') && !Object.hasOwn(decl,'width'),'empty declaration');
        decl.width='31px';check(decl.length===1 && target.style.width==='31px','write');
        """);

    private static void FrameworkStyle() => DomProbe("<label></label><input>", """
        const probe=el('div').style;
        function property(name){
          const key=name.replace(/-([a-z])/g,(_,x)=>x.toUpperCase());
          if(key!=='filter' && key in probe)return key;
          for(const prefix of ['Webkit','Moz','ms']){
            let k=prefix+key[0].toUpperCase()+key.slice(1);if(k in probe)return k;
          }
        }
        const a=document.querySelector('label'),b=document.querySelector('input');
        for(const [target,name,value] of [[a,'width','83px'],[a,'vertical-align','middle'],[b,'width','227px'],
            [b,'padding-left','7px'],[b,'display','inline-block']])target.style[property(name)]=value;
        check(a.style.width==='83px' && b.style.width==='227px' && probe.length===0 && property('filter')==='WebkitFilter','feature probe');
        check(a.getAttribute('style')==='width: 83px; vertical-align: middle;' &&
          b.getAttribute('style')==='width: 227px; padding-left: 7px; display: inline-block;','style hosts');
        """);

    private static void StyleAliases() => DomProbe("", """
        const box=el('main'), decl=box.style;
        decl.cssText='padding-left: 7px !important; --Tone: red;';
        check(decl.paddingLeft==='7px' && decl.getPropertyPriority('padding-left')==='important','cssText');
        decl.paddingLeft=null;decl.webkitTransform='scale(3)';decl.msTransformOrigin='bottom right';decl.cssFloat='left';
        check(decl.WebkitTransform==='scale(3)' && decl.transform==='scale(3)' && decl.MozTransformOrigin==='bottom right' &&
            decl.getPropertyValue('float')==='left','alias');
        check(decl.removeProperty('-o-transform')==='scale(3)' && !decl.transform && 'transform' in decl &&
            decl.cssText==='--Tone: red; transform-origin: bottom right; float: left;','alias deletion '+decl.cssText);
        """);

    private static void Equality() => DomProbe("<meta id=item name=category content=test>", """
        const source=document.getElementById('item'), clone=el('meta');
        clone.setAttribute('content','test');clone.setAttribute('name','category');clone.id='item';
        check(source.isEqualNode(clone)&&!clone.isSameNode(source)&&source.isSameNode(source)&&!source.isEqualNode(null),'identity');
        clone.setAttribute('name','type');check(!source.isEqualNode(clone),'attributes');
        const host=el('article');host.innerHTML='<b>L</b><!--gap--><b>R</b>';
        const copy=host.cloneNode(true);check(copy.isEqualNode(host),'deep');
        copy.lastChild.textContent='left';check(!host.isEqualNode(copy),'text');
        copy.lastChild.remove();check(!copy.isEqualNode(host)&&!host.isEqualNode(copy),'child count');
        """);

    private static void AdjacentMarkup() => DomProbe("<main><div><u>Z</u></div></main><table><tbody><tr></tr></tbody></table>", """
        const root=document.querySelector('main'),box=root.firstChild, keep=box.firstChild;
        box.insertAdjacentHTML('beforebegin','A<i>x</i>');box.insertAdjacentHTML('AFTERBEGIN','<b>Y</b>');
        box.insertAdjacentHTML('beforeend','Q&amp;');box.insertAdjacentHTML('afterend','<s>W</s>!');
        check(root.textContent==='AxYZQ&W!' && box.firstChild.nextSibling===keep,'order');
        box.insertAdjacentText('afterbegin','<em>&amp;');
        check(!box.querySelector('em')&&box.firstChild.data==='<em>&amp;','literal');
        const other=root.querySelector('i');
        check(box.insertAdjacentElement('afterend',other)===other&&box.nextSibling===other,'moved');
        const row=document.querySelector('tr');
        row.insertAdjacentHTML('afterend','<tr><td>new</td></tr>');
        check(row.nextSibling.firstChild.localName==='td','table');
        root.insertAdjacentHTML('afterbegin','<svg><symbol id="pin"></symbol></svg>');
        const svg=root.firstChild;
        svg.insertAdjacentHTML('beforeend','<use xlink:href="#pin"></use>');
        check(svg.lastChild.namespaceURI===svg.namespaceURI &&
          svg.lastChild.getAttributeNS('http://www.w3.org/1999/xlink','href')==='#pin','SVG');
        box.insertAdjacentHTML('beforeend','<script>document.title="leak"<\/script>');
        check(document.title!=='leak','inert');
        """);

    private static void InvalidAdjacent() => DomProbe("", """
        const node=el('article');
        expect('SyntaxError',()=>node.insertAdjacentText('afterend ','A'));
        expect('SyntaxError',()=>node.insertAdjacentHTML('in','B'));
        expect('TypeError',()=>node.insertAdjacentHTML('afterbegin'));
        expect('HierarchyRequestError',()=>node.insertAdjacentElement('afterbegin',node));
        expect('NoModificationAllowedError',()=>node.insertAdjacentHTML('afterend','x'));
        expect('NoModificationAllowedError',()=>document.documentElement.insertAdjacentHTML('beforebegin','x'));
        expect('HierarchyRequestError',()=>document.documentElement.insertAdjacentText('beforebegin','x'));
        check(node.insertAdjacentElement('beforebegin',el('span'))===null&&node.insertAdjacentText('afterend','x')===undefined,'detached');
        const f=document.createDocumentFragment();f.append(node);
        node.insertAdjacentHTML('beforebegin','<small>ok</small>');
        check(f.firstChild.textContent==='ok'&&f.lastChild===node,'fragment');
        """);

    private static void MoveSiblings() => DomProbe("<section><b>P</b><u>Q</u><s>R</s><i>S</i></section>", """
        const root=document.querySelector('section'),[p,q,r,s]=root.children;
        q.after(r,'a',p,r);check(root.textContent==='QaPRS','after');
        r.before(q,r,'b');check(root.textContent==='aPQRbS','before');
        const text=root.firstChild;text.after('<x>');text.replaceWith('c');check(root.textContent==='c<x>PQRbS','literal');
        const f=document.createDocumentFragment();f.replaceChildren(p,'d',q);root.replaceChildren(s,f,'e');
        check(root.textContent==='SPdQe'&&!r.isConnected&&!f.hasChildNodes(),'replacement');
        root.lastChild.remove();root.replaceChildren();check(!root.hasChildNodes(),'clear');
        const comment=document.createComment('note');document.prepend(comment);document.doctype.after(comment);
        check(comment.nextSibling===document.documentElement,'prolog');
        document.append(comment);check(document.lastChild===comment,'epilog');
        expect('HierarchyRequestError',()=>document.replaceChildren(p,q));check(document.body,'failure atomicity');
        """);

    private static void CharacterEdits() => DomProbe("<div><i></i><u></u></div>", """
        const root=document.querySelector('div');root.firstChild.insertAdjacentText('afterend','west');
        const n=root.firstChild.nextSibling;
        n.deleteData(1,1);n.insertData(1,'E');n.appendData('?');n.replaceData(2,2,'ST');
        check(n.substringData(1,99)==='EST?','replacement');
        const second=n.splitText(2);
        check(second.wholeText==='wEST?' && second.data==='ST?' &&
          second.previousElementSibling===root.firstChild && n.nextElementSibling===root.lastChild,'split');
        root.normalize();check(!second.parentNode&&n.data==='wEST?'&&root.childNodes.length===3,'normalize');
        expect('IndexSizeError',()=>n.deleteData(-1,2));
        """);

    private static void AttributeIdentity() => DomProbe("", """
        const e=el('section'),map=e.attributes, attr=document.createAttribute('DATA-Mode');
        check(attr instanceof Attr && attr instanceof Node && attr.nodeType===2 && attr.name==='data-mode' &&
          attr.localName===attr.name && attr.value==='' && attr.ownerDocument===document && attr.ownerElement===null &&
          attr.specified && !attr.prefix && !attr.namespaceURI, 'new attribute');
        attr.value='on';
        check(e.setAttributeNode(attr)===null && attr.ownerElement===e && map.length===1 &&
          e.dataset.mode==='on' && map.setNamedItem(attr)===attr,'attach');
        attr.nodeValue='off';check(e.getAttribute('data-mode')==='off' && attr.textContent==='off','node value');
        e.dataset.mode='other';
        const fresh=document.createAttribute('data-mode');fresh.textContent='new';
        check(map.setNamedItem(fresh)===attr && !attr.ownerElement && attr.ownerDocument===document &&
          attr.value==='other' && map[0]===fresh && e.dataset.mode==='new','replacement');
        check(e.removeAttributeNode(fresh)===fresh && !fresh.ownerElement && fresh.value==='new','remove');
        e.setAttributeNode(attr);
        check(map.removeNamedItem('data-mode')===attr && !attr.ownerElement && map.length===0,'reattach');
        """);

    private static void AttributeErrors() => DomProbe("", """
        const a=el('div'), b=el('section'), attr=document.createAttribute('title');
        a.setAttributeNode(attr);
        expect('TypeError',()=>document.createAttribute());
        expect('TypeError',()=>document.createAttributeNS(null));
        expect('InvalidCharacterError',()=>document.createAttribute('has space'));
        for(const [ns,name] of [['','p:item'],['urn:demo','xmlns'],['urn:demo','xml:space']])
          expect('NamespaceError',()=>document.createAttributeNS(ns,name));
        expect('TypeError',()=>a.attributes.setNamedItem(b));
        expect('InUseAttributeError',()=>b.setAttributeNodeNS(attr));
        expect('InUseAttributeError',()=>b.attributes.setNamedItem(attr));
        expect('NotFoundError',()=>b.attributes.removeNamedItemNS(null,'title'));
        expect('NotFoundError',()=>a.removeAttributeNode(document.createAttribute('title')));
        check(!b.attributes.length && a.getAttributeNode('title')===attr,'not atomic');
        """);

    private static void AttributeNameAndNamespace() => DomProbe("", """
        const node=el('div'), first=document.createAttributeNS('urn:one','one:mode');
        const other=document.createAttributeNS('urn:two','two:mode');
        first.value='one';other.value='two';
        check(node.setAttributeNode(first)===null && node.setAttributeNode(other)===null &&
          node.attributes.length===2 && node.getAttributeNodeNS('urn:one','mode')===first &&
          node.getAttributeNodeNS('urn:two','mode')===other,'namespace/local-name key');
        const replacement=document.createAttributeNS('urn:one','alias:mode');replacement.value='updated';
        check(node.setAttributeNodeNS(replacement)===first && !first.ownerElement &&
          node.attributes.length===2 && node.getAttributeNodeNS('urn:one','mode')===replacement &&
          replacement.name==='alias:mode' && node.getAttributeNodeNS('urn:two','mode')===other,'qualified-name replacement');
        check(node.attributes.removeNamedItemNS('urn:two','mode')===other && !other.ownerElement &&
          node.attributes.length===1 && node.getAttributeNodeNS('urn:one','mode')===replacement,'namespace removal');
        """);

    private static void CanvasPlainWidth() => DomProbe("", """
        const c=el('canvas'), brush=c.getContext('2d'), width=document.createAttribute('width');
        width.value='41';brush.globalAlpha=.25;c.setAttributeNode(width);
        check(c.width===41 && brush.globalAlpha===1,'attach');
        brush.globalAlpha=.25;c.attributes.setNamedItemNS(document.createAttributeNS('urn:test','x:width'));
        check(brush.globalAlpha===.25,'namespace reset');
        width.value='58';check(c.width===58 && brush.globalAlpha===1,'width update');
        brush.globalAlpha=.25;c.attributes.removeNamedItem('width');
        check(c.width===300 && brush.globalAlpha===1,'width removal');
        """);

    private static void AttributeNamespace() => DomProbe("<svg xmlns:xlink='http://www.w3.org/1999/xlink' xlink:href='#a'></svg>", """
        const svg=document.querySelector('svg'), ns='http://www.w3.org/1999/xlink';
        check(svg.getAttributeNodeNS(ns,'href').value==='#a' && svg.getAttributeNodeNS(null,'href')===null &&
          svg.attributes.getNamedItemNS(null,'href')===null,'namespace confusion');
        const box=el('div');box.dataset.kind='before';
        const attr=box.getAttributeNode('data-kind');
        box.removeAttributeNode(attr);attr.value='later';check(!box.hasAttribute('data-kind'),'detach');
        box.setAttributeNode(attr);check(box.dataset.kind==='later' && attr.value==='later','reattach');
        """);

    private static void SvgHref() => DomProbe("<svg></svg>", """
        const root=document.querySelector('svg'), link=document.createElementNS(root.namespaceURI,'use');
        const ns='http://www.w3.org/1999/xlink';
        link.setAttributeNS(ns,'xlink:href','#first');root.append(link);
        check(link.getAttribute('xlink:href')==='#first' && link.hasAttributeNS(ns,'href') &&
          !link.hasAttributeNS(null,'href') && link.getAttributeNS(ns,'xlink:href')===null,'qualified names');
        link.setAttributeNS(null,'href','#regular');link.setAttributeNS(ns,'xlink:href','#second');
        check(link.getAttributeNS(ns,'href')==='#second' && link.getAttributeNS('','href')==='#regular' &&
          link.getAttributeNodeNS(ns,'href').prefix==='xlink' && link.attributes.length===2,'update');
        link.removeAttributeNS(ns,'href');
        check(!link.hasAttributeNS(ns,'href') && link.getAttributeNS(ns,'href')===null &&
          link.getAttribute('href')==='#regular','independence');
        link.removeAttributeNS('','href');check(!link.attributes.length,'empty');
        """);
}
