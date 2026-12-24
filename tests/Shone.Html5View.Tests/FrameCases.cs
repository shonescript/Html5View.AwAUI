using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static partial class Program
{
    private static void FrameCases()
    {
        Case("H-0139[1]", FormNamedControls);
        Case("H-0139[2]", FormNamedControls);
        Case("H-0139[3]", FormNamedControls);
        Case("H-0140[1]", NamedMutationsAndWindowProperties);
        Case("H-0140[2]", NamedMutationsAndWindowProperties);
        Case("H-0140[3]", NamedMutationsAndWindowProperties);
        Case("H-0141[1]", BlankFrameIdentity);
        Case("H-0141[2]", BlankFrameIdentity);
        Case("H-0141[3]", BlankFrameIdentity);
        Case("H-0142[1]", UnavailableFrameIsolation);
        Case("H-0142[2]", UnavailableFrameIsolation);
        Case("H-0142[3]", UnavailableFrameIsolation);
        Case("H-0143[1]", FrameDocumentStream);
        Case("H-0143[2]", FrameDocumentStream);
        Case("H-0143[3]", FrameDocumentStream);
    }

    private static void FormNamedControls() => DomProbe("<form id=account name=login><input id=first name=email><input id=second name=email><button id=send name=submit></button></form><input id=outside name=email>", """
        const form=document.forms.login, email=form.elements.namedItem('email'), submit=form.elements.namedItem('submit');
        check(form===document.getElementById('account') && document.forms.length===1 &&
          form.elements.length===3 && email===document.getElementById('first') &&
          submit===document.getElementById('send') && form.elements[0]===email,'form names');
        """);

    private static void NamedMutationsAndWindowProperties() => DomProbe("<form id=account name=login></form><input id=field name=old>", """
        const form=document.forms.login, field=document.getElementById('field');
        window.name='fixed';
        check(document.forms.login===form && window.login===form && window.name==='fixed','initial names');
        form.name='renamed';field.name='new';
        check(document.forms.login===undefined && document.forms.renamed===form && window.login===undefined &&
          window.renamed===form && document.getElementsByName('new')[0]===field,'updated names');
        """);

    private static void BlankFrameIdentity() => DomProbe("<iframe id=child name=panel></iframe>", """
        const frame=document.querySelector('iframe'), view=frame.contentWindow, child=frame.contentDocument;
        if(!(view && child && child!==document && view.document===child && view.frameElement===frame &&
          view.parent===window && view.top===window && view.self===view && view.window===view &&
          view.innerWidth===300 && view.innerHeight===150))
          throw Error([!!view,!!child,child===document,view?.document===child,view?.frameElement===frame,
            view?.parent===window,view?.top===window,view?.self===view,view?.window===view,view?.innerWidth,view?.innerHeight].join(','));
        """);

    private static void UnavailableFrameIsolation() => DomProbe("<iframe id=remote src='https://cross.invalid/page'></iframe><iframe id=blocked sandbox srcdoc='<p>hidden</p>'></iframe>", """
        const remote=document.querySelector('#remote'), blocked=document.querySelector('#blocked');
        check(remote.contentWindow && remote.contentWindow.document===null && remote.contentWindow!==window &&
          blocked.contentWindow && blocked.contentWindow.document===null && blocked.contentWindow!==window,
          'unavailable frame alias');
        """);

    private static void FrameDocumentStream() => DomProbe("<iframe id=child></iframe>", """
        const frame=document.querySelector('iframe'), child=frame.contentDocument, title=document.title;
        child.open();child.write("<p id=state>ready</p><script>document.title='leaked'<\/script>");child.close();
        check(child.getElementById('state').textContent==='ready' && document.title===title &&
          child.querySelector('script')!==null,'child stream');
        """);
}
