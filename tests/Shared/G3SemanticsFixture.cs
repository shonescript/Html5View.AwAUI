namespace Shone.Html5;

// Shared by the headless and native/WebView G3 semantics checks.
internal static class G3SemanticsFixture
{
    internal const string Html = """
        <!doctype html><style>body{margin:0}#swatch{width:96px;height:48px;background:#2b8a5a}</style>
        <body><div id="swatch"></div><div id="out">PENDING</div>
        <p id="para">one<div id="block">two</div>three</p>
        <ul id="list"><li id="first">A<li id="second">B</ul>
        <div id="close"><span id="kept">A</wrong>B</span></div>
        <div id="entities" title="A&amp;B &#x1f642; &apos;&colon;&#0;&#x80;&amp">&copy &lt;b&gt; &#x1F642; &apos;&colon;&#0;&#x80;&amp</div>
        <div id="ambiguous" data-literal="&ampx">&ampx</div>
        <div id="unknown">&notARealEntity; &xyzQ; &notin;</div>
        <table id="table"></table><select id="select"></select><textarea id="area"></textarea>
        <div id="reflect" class="before" title="tip"></div>
        <script>
        (() => {
          const out = document.getElementById('out');
          const check = (condition, label) => { if (!condition) throw Error(label); };
          try {
            const para = document.getElementById('para'), block = document.getElementById('block');
            check(para.parentNode === document.body && para.nextSibling === block && block.textContent === 'two', 'p auto-close');
            check(document.getElementById('first').nextSibling === document.getElementById('second'), 'li auto-close');
            check(document.getElementById('kept').textContent === 'AB' && document.getElementById('kept').parentNode.id === 'close',
              'unmatched end tag must not pop an open element');
            check(document.getElementById('unknown').textContent === '¬ARealEntity; &xyzQ; ∉',
              'legacy prefix and unknown character references');
            check(document.getElementById('entities').textContent === "© <b> 🙂 ':\uFFFD€&" &&
              document.getElementById('entities').title === "A&B 🙂 ':\uFFFD€&", 'named, numeric, C1 and semicolonless references');
            check(document.getElementById('ambiguous').getAttribute('data-literal') === '&ampx' &&
              document.getElementById('ambiguous').textContent === '&x', 'attribute ambiguous ampersand and text legacy reference');

            const table = document.getElementById('table');
            table.innerHTML = '<tr><td>A<td>B</tr><tr><td>C';
            check(table.firstChild.tagName === 'TBODY' && table.querySelectorAll('tr').length === 2 &&
              table.querySelectorAll('td').length === 3 && table.querySelectorAll('tr')[0].children[1].textContent === 'B', 'table-context fragment');
            const select = document.getElementById('select');
            select.innerHTML = '<option>one<option value="2">two';
            check(select.children.length === 2 && select.children[0].textContent === 'one' &&
              select.children[1].textContent === 'two' && select.children[1].value === '2' &&
              select.children[1] instanceof HTMLOptionElement, 'select-context fragment and option value');
            const area = document.getElementById('area');
            area.innerHTML = '<b>&amp;</b>';
            check(area instanceof HTMLTextAreaElement && area.value === '<b>&</b>' && area.textContent === '<b>&</b>',
              'RCDATA-context fragment and textarea initial value');
            area.value = 'edited';
            check(area.value === 'edited' && area.textContent === '<b>&</b>', 'textarea dirty value is separate from text content');

            const reflected = document.getElementById('reflect');
            check(reflected.id === 'reflect' && reflected.className === 'before' && reflected.title === 'tip', 'initial reflected strings');
            reflected.id = 'renamed'; reflected.className = 'after'; reflected.title = 17;
            reflected.lang = 'en'; reflected.dir = 'RTL'; reflected.accessKey = 'k';
            reflected.contentEditable = 'TRUE'; reflected.draggable = true; reflected.spellcheck = false; reflected.tabIndex = 4;
            check(reflected.getAttribute('id') === 'renamed' && reflected.getAttribute('class') === 'after' &&
              reflected.title === '17' && reflected.lang === 'en' && reflected.dir === 'rtl' &&
              reflected.accessKey === 'k' && reflected.contentEditable === 'true' && reflected.draggable &&
              !reflected.spellcheck && reflected.tabIndex === 4, 'reflected setters and normalization');
            reflected.removeAttribute('draggable'); reflected.removeAttribute('spellcheck'); reflected.removeAttribute('tabindex');
            reflected.setAttribute('contenteditable', 'invalid');
            check(reflected.draggable === false && reflected.spellcheck === true && reflected.tabIndex === -1 &&
              reflected.contentEditable === 'inherit', 'reflected defaults');
            out.textContent = 'PASS';
          } catch (error) { out.textContent = 'FAIL: ' + error.message; }
        })();
        </script></body>
        """;
}
