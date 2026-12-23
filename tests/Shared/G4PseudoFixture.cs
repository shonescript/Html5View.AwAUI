namespace Shone.Html5;

internal static class G4PseudoFixture
{
    internal const string Html = """
        <style id="sheet">
          body { margin:0; font:16px/20px monospace }
          .generated::before { content:'a'; }
          #host::before { content:'[ '; }
          #host::after { content:' ]'; }
          #toggle::before { content:none; }
          #toggle.active::before { content:'generated text '; }
          #bad::before { content:attr(title); }
          #suppressed::before { content:'ignored' !important; }
          #suppressed::before { content:normal; }
        </style>
        <span id="host" class="generated">text</span><span id="next">next</span>
        <span id="toggle">t</span><span id="after-toggle">z</span>
        <span id="bad" title="not expanded">b</span><span id="after-bad">q</span>
        <span id="suppressed">s</span><span id="after-suppressed">k</span><span id="out"></span>
        """;
}
