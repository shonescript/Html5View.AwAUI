using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class SemanticObjectChecks
{
    internal static void Run()
    {
        using var doc = HtmlDocument.ParseTrusted("""
            <html><head><meta id="metadata" name="test" content="initial"><style id="sheet" media="screen"></style></head>
            <body><main id="main" translate="no">
              <div id="outer" title="markup" lang="zh" dir="RTL"><span id="inner"></span></div>
              <h2 id="heading">Heading</h2><p id="para">Paragraph</p><x-card id="custom"></x-card>
              <ol id="ordered" start=" +007tail" reversed="false"><li id="item" value="-2">Entry</li></ol>
              <ul id="unordered"><li></li></ul><dl id="description"><dt>Term</dt><dd>Definition</dd></dl>
              <time id="date" datetime="2026-12-22">December</time><data id="datum" value="001">One</data>
              <q id="quote" cite="quotes.html">Inline</q><blockquote id="block">Block</blockquote>
              <ins id="addition">Added</ins><del id="edit" datetime="2026-12-20">Deleted</del>
              <details id="detail" name="fold" open="false"><summary id="summary">More</summary></details>
              <a id="anchor" href="elsewhere.html" rel="author">Example <span id="linkChild">site</span></a>
              <img id="image" alt="Picture" loading="LAZY" crossorigin="wrong">
              <canvas id="canvas" width="20" height="10"></canvas><template id="template"></template>
              <output id="result"></output>
            </main>
            <script>
            function verifySemantic(condition, description) {
              if (!condition) throw new Error('Semantic objects: ' + description);
            }
            const by = id => document.getElementById(id);
            const ok = verifySemantic;
            const outer = by('outer'), inner = by('inner'), ordered = by('ordered'), item = by('item');
            const canvas = by('canvas'), template = by('template'), detail = by('detail');
            const anchor = by('anchor'), image = by('image'), date = by('date'), edit = by('edit');
            ok(outer instanceof HTMLDivElement && outer instanceof HTMLElement && outer instanceof Element &&
              outer instanceof Node && !(outer instanceof HTMLSpanElement), 'inheritance and distinct interfaces');
            ok(Object.getPrototypeOf(outer) === HTMLDivElement.prototype &&
              Object.getPrototypeOf(HTMLDivElement.prototype) === HTMLElement.prototype &&
              by('outer') === document.querySelector('#outer'), 'shared prototypes and wrapper identity');
            ok(inner instanceof HTMLSpanElement && by('heading') instanceof HTMLHeadingElement &&
              document.createElement('H6') instanceof HTMLHeadingElement && by('para') instanceof HTMLParagraphElement,
              'parsed and dynamically created formatting elements');
            ok(Object.getPrototypeOf(by('main')) === HTMLElement.prototype &&
              Object.getPrototypeOf(by('custom')) === HTMLElement.prototype &&
              Object.getPrototypeOf(by('summary')) === HTMLElement.prototype && !('open' in by('summary')) &&
              !(document.createTextNode('text') instanceof HTMLElement) && !(document instanceof HTMLElement),
              'generic elements, summary, and non-elements');
            ok(canvas instanceof HTMLCanvasElement && canvas instanceof HTMLElement &&
              canvas.getContext('2d') === canvas.getContext('2d') && canvas.getContext('unsupported') === null &&
              template instanceof HTMLTemplateElement && template instanceof HTMLElement,
              'canvas and template keep their dedicated interfaces');
            let rejected = false;
            try { new HTMLTimeElement(); } catch (error) { rejected = error instanceof TypeError; }
            ok(rejected, 'HTML elements are created by the document, not direct construction');
            rejected = false;
            try { Object.getOwnPropertyDescriptor(HTMLTimeElement.prototype, 'dateTime').get.call(outer); }
            catch (error) { rejected = error instanceof TypeError; }
            ok(rejected, 'specialized accessor rejects another DOM interface');

            ok(outer.title === 'markup' && outer.lang === 'zh' && outer.dir === 'rtl' &&
              inner.title === '' && inner.lang === '' && inner.dir === '', 'global own-attribute reflection');
            outer.id = 'outer-2'; outer.className = 'renamed'; outer.accessKey = 'x';
            outer.contentEditable = 'TRUE'; outer.draggable = true; outer.spellcheck = false; outer.tabIndex = 6;
            ok(outer.getAttribute('id') === 'outer-2' && outer.getAttribute('class') === 'renamed' &&
              outer.accessKey === 'x' && outer.contentEditable === 'true' && outer.draggable && !outer.spellcheck &&
              outer.tabIndex === 6, 'common reflected attributes write through content attributes');
            outer.removeAttribute('draggable'); outer.removeAttribute('spellcheck'); outer.removeAttribute('tabindex');
            outer.contentEditable = 'invalid';
            ok(!outer.draggable && outer.spellcheck && outer.tabIndex === -1 && outer.contentEditable === 'inherit',
              'common reflected attributes preserve invalid/default states');
            outer.title = 42;
            outer.lang = 'en-GB';
            outer.dir = 'sideways';
            ok(outer.getAttribute('title') === '42' && outer.getAttribute('lang') === 'en-GB' &&
              outer.getAttribute('dir') === 'sideways' && outer.dir === '', 'string conversion and unknown direction');
            outer.setAttribute('dir', 'AUTO');
            ok(outer.dir === 'auto' && inner.hidden === false && !inner.translate, 'keyword and inherited translation');
            inner.hidden = 'until-found';
            ok(inner.hidden === 'until-found' && inner.getAttribute('hidden') === 'until-found', 'hidden keyword');
            inner.setAttribute('hidden', 'false');
            ok(inner.hidden === true, 'hidden invalid value still hides');
            inner.hidden = false;
            ok(inner.hidden === false && !inner.hasAttribute('hidden'), 'remove hidden through property');
            inner.translate = true;
            ok(inner.translate && inner.getAttribute('translate') === 'yes', 'translation override');
            inner.setAttribute('translate', 'invalid');
            ok(!inner.translate, 'invalid translation inherits');
            inner.remove();
            ok(!inner.isConnected && inner.translate, 'detached element default translation');
            outer.appendChild(inner);
            ok(by('inner') === inner && !inner.translate, 'reattach same wrapper and inherit again');

            ok(ordered instanceof HTMLOListElement && item instanceof HTMLLIElement &&
              by('unordered') instanceof HTMLUListElement && by('description') instanceof HTMLDListElement &&
              ordered.reversed && ordered.start === 7 && item.value === -2, 'list prototypes and integer parsing');
            ordered.reversed = false;
            ordered.type = 'I';
            ok(!ordered.hasAttribute('reversed') && ordered.getAttribute('type') === 'I', 'list boolean and type setters');
            ordered.setAttribute('start', '2147483648');
            ok(ordered.start === 1, 'out-of-range ordered start uses default');
            item.setAttribute('value', ' -2147483648 suffix');
            ok(item.value === -2147483648, 'minimum signed long');
            item.setAttribute('value', '\u00a03');
            ok(item.value === 0, 'non-ASCII whitespace is not accepted');
            ordered.start = -3.7;
            item.value = 4294967297;
            ok(ordered.start === -3 && ordered.getAttribute('start') === '-3' &&
              item.value === 1 && item.getAttribute('value') === '1', 'signed Web IDL long conversion');
            ordered.removeAttribute('start');
            item.removeAttribute('value');
            ordered.reversed = true;
            ok(ordered.start === 1 && item.value === 0 && ordered.getAttribute('reversed') === '',
              'missing list defaults with reversed present');

            ok(date instanceof HTMLTimeElement && date.dateTime === '2026-12-22' &&
              edit instanceof HTMLModElement && by('addition') instanceof HTMLModElement && edit.dateTime === '2026-12-20' &&
              by('datum') instanceof HTMLDataElement && by('datum').value === '001', 'date and data properties');
            date.dateTime = 'not validated as a date';
            edit.removeAttribute('datetime');
            by('datum').value = 12;
            ok(date.getAttribute('datetime') === 'not validated as a date' && edit.dateTime === '' &&
              by('datum').getAttribute('value') === '12', 'date/time and data are plain string reflections');
            ok(by('quote') instanceof HTMLQuoteElement && by('block') instanceof HTMLQuoteElement &&
              by('quote').getAttribute('cite') === 'quotes.html', 'both quote tags share their interface');
            by('block').setAttribute('cite', '#source');
            ok(by('block').getAttribute('cite') === '#source' && !('cite' in by('block')), 'citation is content metadata until URL support');

            ok(detail instanceof HTMLDetailsElement && detail.open && detail.name === 'fold', 'details types and presence');
            detail.open = false;
            detail.name = 'renamed';
            ok(!detail.open && !detail.hasAttribute('open') && detail.getAttribute('name') === 'renamed', 'details setters');
            detail.open = true;
            ok(detail.getAttribute('open') === '', 'open writes the empty content attribute');

            ok(anchor instanceof HTMLAnchorElement && anchor.text === 'Example site' && anchor.rel === 'author' &&
              anchor.target === '' && anchor.download === '', 'anchor text and metadata');
            anchor.text = 'Updated label';
            anchor.target = '_blank';
            anchor.download = 'offline.txt';
            anchor.hreflang = 'en';
            anchor.referrerPolicy = 'NO-REFERRER';
            ok(anchor.textContent === 'Updated label' && by('linkChild') === null && anchor.getAttribute('target') === '_blank' &&
              anchor.getAttribute('download') === 'offline.txt' && anchor.getAttribute('hreflang') === 'en' &&
              anchor.getAttribute('referrerpolicy') === 'NO-REFERRER' && anchor.referrerPolicy === 'no-referrer', 'anchor setters');
            anchor.setAttribute('referrerpolicy', 'bad');
            ok(anchor.referrerPolicy === '' && anchor.getAttribute('href') === 'elsewhere.html' && anchor.href === 'elsewhere.html',
              'invalid policy and offline href reflection');
            anchor.click();
            ok(by('anchor') === anchor, 'anchor click does not navigate');

            ok(image instanceof HTMLImageElement && image.alt === 'Picture' && image.loading === 'lazy' &&
              image.decoding === 'auto' && image.crossOrigin === 'anonymous' && image.fetchPriority === 'auto', 'image metadata');
            image.alt = 'Replacement';
            image.loading = 'bad';
            image.decoding = 'ASYNC';
            image.crossOrigin = 'USE-CREDENTIALS';
            image.fetchPriority = 'LOW';
            image.srcset = 'offline.png 2x';
            ok(image.getAttribute('alt') === 'Replacement' && image.getAttribute('loading') === 'bad' && image.loading === 'eager' &&
              image.decoding === 'async' && image.crossOrigin === 'use-credentials' && image.fetchPriority === 'low' &&
              image.getAttribute('srcset') === 'offline.png 2x' && !image.hasAttribute('src'), 'image keyword and hint mutations');
            image.crossOrigin = null;
            ok(image.crossOrigin === null && !image.hasAttribute('crossorigin'), 'nullable image credential metadata');

            const metadata = by('metadata'), sheet = by('sheet');
            ok(metadata instanceof HTMLMetaElement && metadata.name === 'test' && metadata.content === 'initial' &&
              sheet instanceof HTMLStyleElement && sheet.media === 'screen', 'metadata interfaces');
            metadata.httpEquiv = 'refresh';
            metadata.content = '0; url=offline.html';
            sheet.media = 'print';
            ok(metadata.getAttribute('http-equiv') === 'refresh' && metadata.getAttribute('content') === '0; url=offline.html' &&
              sheet.getAttribute('media') === 'print', 'metadata reflection without navigation');
            by('result').textContent = 'script ran';
            </script></body></html>
            """);
        doc.Layout(new TestTextEngine(), new Size(640, 480));
        if (doc.GetText("result") != "script ran")
            throw new InvalidOperationException("Semantic objects: trusted assertions did not run.");

        // Both directions use the same attribute storage, even when the host performs the write.
        doc.SetAttribute("date", "datetime", "2030-01-02");
        doc.SetAttribute("ordered", "start", "12");
        doc.SetAttribute("detail", "open", null);
        doc.Evaluate("ok(date.dateTime === '2030-01-02' && ordered.start === 12 && !detail.open, 'host mutations reflected immediately');");
    }
}
