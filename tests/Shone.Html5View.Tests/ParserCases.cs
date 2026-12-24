using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void ParserCases()
    {
        Case("H-0144", ParsedSvgSprite);
        Case("H-0145", XmlQualifiedNames);
        Case("H-0146", DocumentMimeModes);
        Case("H-0147", XmlFailureIsAtomic);
        Case("H-0148", ParserLimits);
    }

    private static void ParsedSvgSprite() => DomProbe("", """
        const parser=new DOMParser();
        const source=parser.parseFromString('<svg xmlns="http://www.w3.org/2000/svg"><symbol id="pin"><path d="M0 0"/></symbol></svg>','image/svg+xml');
        const sprite=document.importNode(source.documentElement,true);
        document.body.append(sprite);
        check(sprite.namespaceURI==='http://www.w3.org/2000/svg' && sprite.firstElementChild.localName==='symbol' &&
          sprite.firstElementChild.firstElementChild.getAttribute('d')==='M0 0' && sprite.isConnected,'svg import');
        document.querySelector('output').textContent='done';
        """);

    private static void XmlQualifiedNames() => DomProbe("", """
        const parser=new DOMParser();
        const xml=parser.parseFromString('<p:Root xmlns:p="urn:demo" DATA="v"><p:Child><![CDATA[a<b]]></p:Child><!--gap--></p:Root>','application/xml');
        const root=xml.documentElement, child=root.firstElementChild;
        check(xml.contentType==='application/xml' && root.tagName==='p:Root' && root.localName==='Root' &&
          root.prefix==='p' && root.namespaceURI==='urn:demo' && root.getAttribute('DATA')==='v' &&
          child.tagName==='p:Child' && child.textContent==='a<b' && root.lastChild.nodeType===8,'xml names');
        """);

    private static void DocumentMimeModes() => DomProbe("", """
        const parser=new DOMParser();
        const html=parser.parseFromString('<DIV DATA-X="1">Text</DIV>','text/html');
        const xhtml=parser.parseFromString('<DIV xmlns="http://www.w3.org/1999/xhtml">Text</DIV>','application/xhtml+xml');
        check(html.contentType==='text/html' && html.documentElement.localName==='html' &&
          html.body.firstElementChild.localName==='div' && xhtml.contentType==='application/xhtml+xml' &&
          xhtml.documentElement.tagName==='DIV' && xhtml.documentElement.namespaceURI==='http://www.w3.org/1999/xhtml','mime modes');
        try { parser.parseFromString('<x/>','application/octet-stream'); throw Error('unknown type'); }
        catch(e) { check(e.name==='TypeError','unknown type error'); }
        """);

    private static void XmlFailureIsAtomic() => DomProbe("", """
        const parser=new DOMParser();
        const broken=parser.parseFromString('<root><partial/></broken>','application/xml');
        check(broken.documentElement.localName==='parsererror' && broken.documentElement.namespaceURI==='http://www.mozilla.org/newlayout/xml/parsererror.xml' &&
          broken.querySelector('partial')===null && broken.documentElement.textContent.includes('Invalid XML'),'parser error');
        const blocked=parser.parseFromString('<!DOCTYPE root [<!ENTITY x "leak">]><root>&x;</root>','application/xml');
        check(blocked.documentElement.localName==='parsererror' && !blocked.querySelector('leak'),'doctype rejection');
        """);

    private static void ParserLimits()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <output id=out>pending</output><script>
            const parser=new DOMParser();
            let bytes='';
            try { parser.parseFromString('<root>'+('x'.repeat(200))+'</root>','application/xml'); }
            catch(e) { bytes=e.name; }
            let depth='';
            try { parser.parseFromString('<a><b><c><d/></c></b></a>','application/xml'); }
            catch(e) { depth=e.name; }
            const valid=parser.parseFromString('<ok/>','application/xml');
            out.textContent=bytes+'|'+depth+'|'+valid.documentElement.localName;
            </script>
            """);
        page.SetDomParserLimits(64,100,3);
        page.Layout(new TestTextEngine(),new Size(260,100));
        Require(page.GetText("out")=="TypeError|TypeError|ok",page.GetText("out"));
    }
}
