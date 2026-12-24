using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void ProjectionCases()
    {
        Case("H-0121[1]", MetaReflection);
        Case("H-0122[1]", NavigatorVersion);
        Case("H-0123[1]", WindowName);
        Case("H-0124[1]", ErrorDelivery);
        Case("H-0125[1]", CallbackIdentity);
        Case("H-0126[1]", ObserveMedia);
        Case("H-0127[1]", PauseBrand);
        Case("H-0128[1]", MarkOptions);
        Case("H-0129[1]", NavigationTime);
        Case("H-0130[1]", WrappedMark);
        Case("H-0131", UnknownMark);
        Case("H-0132[1]", MouseOptions);
        Case("H-0133[1]", ReuseMouse);
        Case("H-0161[1]", () => ThrownDetails("new TypeError('invalid item')","TypeError: invalid item"));
        Case("H-0161[2]", () => ThrownDetails("{message:'unreachable',name:'ConnectionError'}","ConnectionError: unreachable"));
        Case("H-0161[3]", () => ThrownDetails("{message:'unavailable',get name(){log.textContent='accessed'}}","unavailable"));
        Case("H-0161[4]", () => ThrownDetails("{code:503}","code: 503"));
        Case("H-0448[3]", LocationUrls);
        Case("H-0455[3]", AgentVersions);
        Case("H-0456", ConfiguredVersion);
    }

    private static void MetaReflection() => DomProbe("", """
        const header=el('meta');
        check(header.content===''&&header.name===''&&header.httpEquiv==='','empty meta');
        header.httpEquiv='refresh';header.name='test';document.head.append(header);
        header.setAttribute('content','  60  ');
        check(document.querySelector('meta[name=test]').content.trim()==='60','attribute to property');
        header.content=15;
        check(header.getAttribute('http-equiv')==='refresh'&&header.getAttribute('content')==='15','reflection');
        header.removeAttribute('content');
        check(header.content===''&&el('template').content instanceof DocumentFragment,'reset');
        """);

    private static void NavigatorVersion() => DomProbe("", """
        const n=window.navigator;
        check(n.appVersion.startsWith('5.0')&&n.userAgent==='Mozilla/'+n.appVersion,'agent');
        check(n.vendor.trim()==='Google Inc.'&&n.vendorSub===''&&n.appCodeName==='Mozilla','vendor');
        check(n.appName==='Netscape'&&n.product==='Gecko'&&n.productSub==='20030107','product');
        check(parent.navigator===n,'alias');
        """);

    private static void WindowName() => DomProbe("", """
        const shape=Object.getOwnPropertyDescriptor(self,'name');
        check(shape.configurable&&shape.enumerable&&name==='','initial');
        parent.name=81;check(window.name==='81','number');
        name=null;check(self.name==='null','null');
        """);

    private static void ErrorDelivery() => DomProbe("", """
        const empty=new ErrorEvent('error');
        check(!empty.bubbles&&!empty.cancelable&&empty.error===null&&empty.message===''&&empty.filename===''&&
          empty.colno===0&&empty.lineno===0,'defaults');
        const cause=new RangeError('past end'), trace=[];
        const fault=new ErrorEvent('error',{error:cause,filename:'reader.js',message:'index',
            lineno:'17',colno:8.4,bubbles:true,cancelable:true});
        window.onerror=function(...args){
          check(this===window,'receiver');
          if(args.length===1){trace.push(args[0] instanceof Event?'ordinary':'bad');return false}
          trace.push(args.length===5&&args[4]===cause?args.slice(0,4).join('/'):'invalid');return true
        };
        addEventListener('error',function(e){
          check(this===window&&arguments.length===1&&e===fault&&e instanceof Event&&e.error===cause,'listener');
          trace.push(e.target===document.body?'body':'other');
        },{once:true});
        check(!document.body.dispatchEvent(fault)&&fault.defaultPrevented,'legacy cancel');
        check(!dispatchEvent(new Event('error',{cancelable:true})),'ordinary cancel');
        check(trace.join(',')==='index/reader.js/17/8,body,ordinary',trace.join(','));
        """);

    private static void CallbackIdentity() => DomProbe("<div></div>", """
        const active=document,root=active.defaultView;
        let calls=0;
        root.addEventListener('sample',function(){
          check(this===root&&self===globalThis&&window===root&&parent===top&&parent===self,'aliases');
          check(this.document===active&&active.body.ownerDocument===active,'document');calls++;
        },{once:true});
        self.dispatchEvent(new Event('sample'));top.dispatchEvent(new Event('sample'));
        check(calls===1,'event count');
        """);

    private static void ObserveMedia()
    {
        using var page=ScriptPage("<video></video>", """
            const video=document.querySelector('video'),audio=document.createElement('audio');
            document.body.append(audio);
            const observer=new IntersectionObserver(function(entries,source){
              if(source!==observer||this!==source)throw Error('observer');
              for(const item of entries){
                const media=item.target;
                if(!(media instanceof HTMLMediaElement)||media.pause()!==undefined)throw Error('brand');
                log.textContent+=media===video?'v':media===audio?'a':'?';
              }
            });
            observer.observe(video);observer.observe(audio);
            """);
        page.AdvanceFrame(0);
        page.AdvanceFrame(16);
        Require(page.GetText("log")=="va", "media order or identity");
        page.Evaluate("observer.unobserve(video);observer.observe(video)");
        page.AdvanceFrame(32);
        page.AdvanceFrame(48);
        Require(page.GetText("log")=="vav", "media observation after reattach");
    }

    private static void PauseBrand() => DomProbe("", """
        const pause=HTMLMediaElement.prototype.pause;
        for(const fake of [el('p'),Object.create(HTMLMediaElement.prototype),
          document.createElementNS('http://www.w3.org/2000/svg','audio')])
          expect('TypeError',()=>pause.call(fake));
        const real=el('video');check(pause.call(real)===undefined&&real.paused,'real receiver');
        """);

    private static void MarkOptions() => DomProbe("", """
        const p=performance,late=p.mark('begin',{startTime:'14.25'}),early=p.mark('begin',{startTime:null});
        const all=p.getEntriesByName('begin','mark');
        check(all[0]===early&&all[1]===late&&late.startTime===14.25&&late.duration===0&&early.startTime===0,'sort');
        expect('TypeError',()=>p.mark());expect('TypeError',()=>p.mark('x',false));
        for(const value of [NaN,Infinity,-5])expect('TypeError',()=>p.mark('x',{startTime:value}));
        let code=0;try{p.mark('navigationStart')}catch(e){if(e instanceof DOMException&&e.name==='SyntaxError')code=e.code}
        check(code===12,'reserved name');
        const interval=p.measure('build',{start:'begin',end:27});
        check(interval.duration===27&&interval.startTime===0,'last inserted');
        expect('SyntaxError',()=>p.measure('lost','absent'));
        check(!p.getEntriesByName('lost').length&&p.getEntries().length===3,'failed writes');
        p.clearMeasures('build');check(p.getEntriesByType('mark').length===2&&p.getEntries().length===2,'clear');
        """);

    private static void NavigationTime() => DomProbe("", """
        performance.mark('removed');performance.clearMarks();
        performance.mark('ready',{startTime:18.75});
        const result=performance.measure('startup','navigationStart','ready');
        check(result.startTime===0&&result.duration===18.75&&!performance.getEntriesByName('navigationStart').length,'navigation');
        performance.clearMarks('ready');
        expect('SyntaxError',()=>performance.measure('again','navigationStart','ready'));
        """);

    private static void WrappedMark() => DomProbe("", """
        const api=performance,proto=Performance.prototype,original=proto.mark;
        check(api instanceof Performance&&!Object.hasOwn(api,'mark'),'prototype');
        proto.mark=function(value){return original.call(this,'app/'+value)};
        const wrapped=api.mark('ready');
        check(wrapped.name==='app/ready'&&api.getEntriesByName('app/ready')[0]===wrapped,'wrapped');
        expect('TypeError',()=>original.call({},'fake'));
        proto.mark=original;
        check(!api.getEntriesByName('fake').length&&api.mark('ready').name==='ready','restore');
        """);

    private static void UnknownMark()
    {
        using var page=ScriptPage("", """
            addEventListener('load',()=>performance.measure('elapsed','missing-item'));
            addEventListener('load',()=>log.textContent='alive');
            """);
        List<Exception> errors=[];
        page.ScriptError+=(_,e)=>errors.Add(e);
        page.AdvanceFrame(3);
        page.AdvanceFrame(15);
        Require(errors.Count==1&&errors[0].Message.Contains("SyntaxError: Unknown performance mark: missing-item")&&
            page.GetText("log")=="alive",string.Join(", ",errors));
    }

    private static void MouseOptions() => DomProbe("<article></article>", """
        const target=document.querySelector('article'), root=document.body;
        const action=new MouseEvent('click',{composed:true,cancelable:true,bubbles:true,relatedTarget:root,
          clientX:19,clientY:11,screenX:105,screenY:85,ctrlKey:true,shiftKey:true,view:window,detail:3,button:1,buttons:4});
        check(action instanceof Event&&action instanceof MouseEvent&&!action.isTrusted&&action.composed&&
          action.view===self&&action.relatedTarget===root&&action.detail===3,'init');
        check(action.clientX===19&&action.x===19&&action.clientY===11&&action.y===11&&action.screenY===85&&
          action.screenX===105&&action.buttons===4&&action.button===1,'coordinates');
        check(action.getModifierState('Control')&&action.ctrlKey&&action.shiftKey&&!action.metaKey&&!action.altKey,'keys');
        root.onclick=e=>{
          if(e===action&&e.type==='click'&&e.bubbles&&e.cancelable&&e.target===target)e.preventDefault()
        };
        check(!target.dispatchEvent(action)&&action.defaultPrevented,'propagation');
        const zero=new MouseEvent('pointer');
        check(!zero.bubbles&&zero.view===null&&zero.relatedTarget===null&&zero.buttons===0&&zero.clientX===0,'defaults');
        """);

    private static void ReuseMouse() => DomProbe("<section></section>", """
        const ev=document.createEvent('MouseEvents'),root=document.body;
        check(ev instanceof MouseEvent&&ev instanceof Event&&ev.type===''&&ev.clientX===0&&
          document.createEvent('mouseevent') instanceof MouseEvent&&document.createEvent('Events') instanceof Event,'factory');
        ev.initMouseEvent('mousedown',true,true,window,4,100,80,21,18,true,false,true,false,2,root);
        root.addEventListener('mousedown',e=>{
          e.initMouseEvent('changed');
          check(e.type==='mousedown'&&e.view===window&&e.relatedTarget===root&&e.detail===4&&e.button===2,'dispatch');
          check(e.ctrlKey&&e.shiftKey&&!e.altKey&&!e.metaKey&&e.clientX===21&&e.clientY===18&&
            e.screenX===100&&e.screenY===80,'arguments');e.preventDefault();
        });
        check(!document.querySelector('section').dispatchEvent(ev),'cancel');
        ev.initMouseEvent('mouseup');
        check(ev.type==='mouseup'&&!ev.defaultPrevented&&ev.target===null&&ev.clientX===0&&ev.view===null,'reset');
        check(root.dispatchEvent(ev),'redispatch');
        """);

    private static void ThrownDetails(string expression,string expected)
    {
        using var page=ScriptPage("", "log.textContent='clean';document.addEventListener('DOMContentLoaded',()=>{throw "+expression+"});");
        List<Exception> errors=[];
        page.ScriptError+=(_,error)=>errors.Add(error);
        page.AdvanceFrame(0);
        page.Evaluate("log.textContent+='!'");
        page.AdvanceFrame(16);
        Require(errors.Count==1&&errors[0].Message.Contains(expected)&&page.GetText("log")=="clean!",string.Join(", ",errors));
    }

    private static void LocationUrls()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <output id=result></output><script>
            const log=document.querySelector('output'), address=new URL('',location), trail=[];
            const url=URL.parse({toString(){trail.push(1);return '/index'}},
              {toString(){trail.push(2);return location.href}});
            address.href=new URL('item',address);
            log.textContent=[URL.canParse('',document.location),address.pathname,url.pathname,trail.join('')].join(',');
            </script>
            """);
        page.Address=new Uri("https://host.invalid/list/main?i=5#start");
        page.Layout(new TestTextEngine(), new Size(230,140));
        Require(page.GetText("result")=="true,/list/item,/index,12",page.GetText("result"));
        page.Evaluate("log.textContent=String(URL.parse('relative')===null&&!URL.canParse('relative'))");
        Require(page.GetText("result")=="true","invalid relative accepted");
    }

    private static void AgentVersions()
    {
        using var page=ScriptPage("", """
            const hints=navigator.userAgentData;
            hints.getHighEntropyValues(['fullVersionList']).then(info=>{
              if(!Object.keys(info).includes('fullVersionList')||!Array.isArray(info.fullVersionList))throw Error('shape');
              const chrome=group=>group.find(entry=>entry.brand==='Google Chrome').version;
              const full=chrome(info.fullVersionList);
              if(full.split('.')[0]!==chrome(hints.brands)||!navigator.userAgent.includes('Chrome/'+full+' '))throw Error('version');
              log.textContent=full;
            });
            """);
        string version=page.GetText("log");
        Require(version.Length>0&&HtmlDocument.DefaultUserAgent.Contains("Chrome/"+version+" "),"version mismatch");
        page.Evaluate("hints.getHighEntropyValues([]).then(info=>log.textContent=String('fullVersionList' in info))");
        Require(page.GetText("log")=="false","hint not requested");
    }

    private static void ConfiguredVersion()
    {
        using var page=HtmlDocument.ParseTrusted("""
            <output id=versions></output><script>
            const nav=navigator.userAgentData;
            nav.getHighEntropyValues([]).then(low=>{
              if('fullVersionList' in low)throw Error('unexpected hint');
              return nav.getHighEntropyValues(['architecture','fullVersionList']);
            }).then(high=>document.querySelector('output').textContent=high.fullVersionList.map(
              item=>item.brand+'='+item.version).join(','));
            </script>
            """);
        page.UserAgent="Mozilla/5.0 Chrome/128.0.6164.27 Safari/537.36";
        page.Layout(new TestTextEngine(),new Size(200,100));
        Require(page.GetText("versions")=="Chromium=128.0.6164.27,Google Chrome=128.0.6164.27",page.GetText("versions"));
        RequireThrows<InvalidOperationException>(()=>page.UserAgent="test","active hints changed");
    }
}
