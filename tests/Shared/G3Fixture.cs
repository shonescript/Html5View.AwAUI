namespace Shone.Html5;

// Both hosts read #out after the same synchronous script. No host bridge or external resources.
internal static class G3Fixture
{
    internal const string Html = """
        <!doctype html>
        <title>G3 semantics</title>
        <p id="intro">Intro<ol id="items" start="3"><li id="first" value="7">A<li id="second">B</ol>
        <dl id="terms"><dt id="term">Key<dd id="desc">Value<dt id="next">Next</dl>
        <div id="out">PENDING</div>
        <template id="source"><div id="piece">A</div><script>document.getElementById('out').textContent = 'FAIL: template ran';</script></template>
        <div id="mount"></div>
        <details id="details"><summary id="summary">Show</summary><div id="panel" style="height:22px">Info</div></details>
        <script>
        (function () {
            function byId(id) { return document.getElementById(id); }
            function check(ok, label) { if (!ok) throw new Error(label); }
            try {
                const root = document.documentElement, head = document.querySelector('head');
                check(root.tagName === 'HTML' && head.parentNode === root && document.body.parentNode === root, 'implied roots');
                check(document.title === 'G3 semantics' && document.querySelector('title').parentNode === head, 'document title');

                const list = byId('items'), first = byId('first'), second = byId('second');
                check(byId('intro').parentNode === document.body && byId('intro').nextSibling === list, 'implicit p end');
                check(first.parentNode === list && first.nextSibling === second && second.parentNode === list, 'implicit li end');
                check(byId('term').nextSibling === byId('desc') && byId('desc').nextSibling === byId('next') &&
                      byId('next').parentNode === byId('terms'), 'implicit dt/dd ends');
                check(list.start === 3 && first.value === 7 && second.value === 0, 'initial list values');
                list.start = -2;
                first.value = 11;
                check(list.getAttribute('start') === '-2' && first.getAttribute('value') === '11', 'list property writes');
                list.setAttribute('start', '4');
                first.setAttribute('value', '-1');
                check(list.start === 4 && first.value === -1, 'list attribute writes');

                const source = byId('source'), content = source.content, piece = content.firstChild;
                check(source.firstChild === null && source.content === content && piece.id === 'piece' &&
                      piece.parentNode === content && !piece.isConnected, 'template content');
                check(byId('piece') === null && document.querySelector('#piece') === null, 'template ID isolation');
                check(piece.nextSibling.tagName === 'SCRIPT' && byId('out').textContent === 'PENDING', 'inert template script');

                const fragment = document.createDocumentFragment(), mount = byId('mount');
                const other = document.createElement('div');
                fragment.appendChild(piece);
                fragment.appendChild(other);
                check(content.firstChild.tagName === 'SCRIPT' && piece.parentNode === fragment && byId('piece') === null, 'detached move');
                check(mount.appendChild(fragment) === fragment && fragment.firstChild === null, 'fragment emptied');
                check(mount.firstChild === piece && piece.nextSibling === other && other.parentNode === mount &&
                      piece.isConnected && byId('piece') === piece, 'inserted identity and order');

                mount.innerHTML = '<div id="box" style="display:block;width:96px;height:24px">Box</div>' +
                                  '<script>document.getElementById("out").textContent = "FAIL: innerHTML ran";<\/script>';
                const box = document.querySelector('#box');
                check(!piece.isConnected && piece.parentNode === null && byId('piece') === null, 'replaced subtree');
                check(box === byId('box') && box.parentNode === mount && box.textContent === 'Box', 'innerHTML query');
                check(box.nextSibling.tagName === 'SCRIPT' && byId('out').textContent === 'PENDING', 'inert innerHTML script');
                check(box.offsetWidth === 96 && box.offsetHeight === 24, 'initial size');
                box.style.width = '128px';
                box.style.height = '32px';
                const rect = box.getBoundingClientRect();
                check(rect.width === 128 && rect.height === 32 && box.offsetWidth === 128 && box.offsetHeight === 32, 'synchronous size');
                const live = mount.children, snapshot = mount.querySelectorAll('div, script');
                const oldText = box.firstChild;
                box.textContent = 'Changed';
                check(oldText.data === 'Box' && !oldText.isConnected && oldText !== box.firstChild, 'text replacement identity');
                mount.innerHTML = '<article><em class="key">value</em></article>';
                const key = mount.querySelector('article > em.key');
                check(live.length === 1 && live[0] === key.closest('article') && snapshot.length === 2 &&
                      snapshot[0] === box && !box.isConnected, 'live children and static query');
                const details = byId('details'), summary = byId('summary'), panel = byId('panel');
                const collapsedHeight = details.offsetHeight;
                check(!details.open && collapsedHeight === summary.offsetHeight, 'closed details');
                summary.addEventListener('click', e => e.preventDefault(), {once:true});
                summary.click();
                check(!details.open, 'canceled disclosure');
                summary.click();
                check(details.open && panel.offsetHeight === 22 && details.offsetHeight === collapsedHeight + 22, 'summary activation');
                details.open = false;
                check(!details.open && details.offsetHeight === collapsedHeight, 'programmatic collapse');
                byId('out').textContent = 'PASS';
            } catch (error) {
                byId('out').textContent = 'FAIL: ' + error.message;
            }
        })();
        </script>
        """;
}
