using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

internal static class G3VariableChecks
{
    internal static void Run()
    {
        var dom = DomTree.Parse("""
            <style>
              #parent { --alias:var(--X); --X:31px; --x:13px; --pick:15px; color:#123456 }
              .base { --pick:21px!important; --pick:17px; --X:9px }
              #child { --X:42px; width:var(--alias); height:VAR(--x); padding:var(--pick) var(--X); padding-left:1px }
              #bad { --a:var(--b,9px); --b:var(--a); --ok:var(--a,19px); --z:var(--x,var(--z));
                     width:var(--ok); height:var(--b,var(--missing, 27px)); padding:var(--z, 8px);
                     background:var(--none, rgb(1, 2, 3)); color:red; color:var(--missing) }
              #invalid { --v:blue; --n:12; width:56px; width:var(--v,20px); height:var(--n)px;
                         padding:3px; padding:var(--missing); padding-top:7px; margin:var(--missing, 4px) }
              #grid { --space:5px 9px; gap:var(--space); column-gap:12px; grid-template-columns:var(--cols, 1fr 2fr) }
              #outside { width:var(--absent, 10px) }
            </style>
            <div id=parent class=base style="--pick:11px"><div id=child></div><div id=bad></div><div id=invalid></div><div id=grid></div></div>
            <div id=outside></div>
            """);
        var css = new CssCascade(dom);
        var parent = css.Compute(dom.ById("parent"), new());
        BoxStyle Child(string id) => css.Compute(dom.ById(id), parent);
        Check(Child("child") is { Width: 31, Height: 13, PaddingTop: 21, PaddingRight: 42, PaddingLeft: 1 },
            "case, important, specificity, computed parent aliases and longhand order");
        var bad = Child("bad");
        Check(bad is { Width: 19, Height: 27, PaddingLeft: 8 } && bad.Foreground == parent.Foreground &&
            bad.Background == Color.FromRgb(1, 2, 3), "cycle including unused fallback, dependent and nested fallback");
        Check(Child("invalid") is { Width: null, Height: null, PaddingTop: 7, PaddingRight: 0, MarginTop: 4 },
            "invalid computed values unset, do not recascade or concatenate tokens");
        Check(Child("grid").Grid is { Columns: not null } grid && grid.RowGap.Value == 5 && grid.ColumnGap.Value == 12,
            "Grid variable shorthand and track fallback");
        Check(css.Compute(dom.ById("outside"), new()).Width == 10 && css.EnvironmentAt(dom.ById("outside")) == null,
            "empty environment fallback");
        string inlineGrid = CssCascade.SetProperty(null, "gap", "var(--Space) !important");
        Check(CssCascade.GetProperty(inlineGrid, "gap", out bool priority) == "var(--Space)" && priority &&
            CssCascade.GetProperty(inlineGrid, "row-gap") == null, "CSSOM pending Grid shorthand");
        dom.SetAttribute(dom.ById("child"), "style", "--X:unset;--x:initial;width:var(--X);height:var(--x, 6px)");
        Check(Child("child") is { Width: 31, Height: 6 }, "custom property wide keywords");
        var chain = new System.Text.StringBuilder("--a0:1px;");
        for (int i = 1; i <= 28; i++) chain.Append($"--a{i}:var(--a{i-1}) var(--a{i-1});");
        dom.SetAttribute(dom.ById("outside"), "style", chain.Append("height:var(--a28,14px)").ToString());
        Check(css.Compute(dom.ById("outside"), new()).Height == 14, "bounded expansion");

        using var page = HtmlDocument.ParseTrusted("""
            <style>.small{--W:17px}.large{--W:39px}#leaf{width:var(--W);height:var(--w,8px)}</style>
            <div id=host class=small><div><div id=leaf></div></div></div>
            """);
        page.Layout(new TestTextEngine(), new Size(400, 200));
        page.Evaluate("""
            const p=document.getElementById('host'), leaf=document.getElementById('leaf');
            if(leaf.offsetWidth!==17)throw Error('initial inheritance');
            p.className='large'; if(leaf.offsetWidth!==39)throw Error('class update');
            p.style.setProperty('--w','12px'); p.style.setProperty('--W','44px','important');
            if(leaf.offsetWidth!==44 || leaf.offsetHeight!==12 || p.style.getPropertyPriority('--W')!=='important' ||
               p.style.getPropertyPriority('--w')!=='' || p.style.getPropertyValue('--w')!=='12px')throw Error('CSSOM case/priority');
            if(p.style.removeProperty('--W')!=='44px' || leaf.offsetWidth!==39 || leaf.offsetHeight!==12)throw Error('remove');
            leaf.style.width='var(--w)'; p.style.setProperty('--w','24px');
            if(leaf.offsetWidth!==24 || leaf.offsetHeight!==24)throw Error('inline var mutation');
            """);
        var rect = page.GetBoundingClientRect("leaf");
        page.RecalculateForComparison();
        Check(rect == page.GetBoundingClientRect("leaf"), "incremental vs full");
        using var scopes = HtmlDocument.Parse("""
            <style>.pair{width:var(--w,7px);height:var(--h,6px)}.pair{margin-left:var(--w,2px)}</style>
            <div id=a style='--w:18px'><div id=x class=pair></div><div id=y class=pair></div></div>
            <div id=b style='--w:29px'><div id=z class=pair></div></div>
            """);
        scopes.Layout(new TestTextEngine(), new Size(400,200));
        for (int i = 0; i < 8; i++)
        {
            int w = i % 2 == 0 ? 18 : 31;
            scopes.SetAttribute("a", "style", $"--w:{w}px");
            Check(scopes.GetBoundingClientRect("x").Width == w && scopes.GetBoundingClientRect("y").Width == w &&
                scopes.GetBoundingClientRect("z").Width == 29, "per-environment deferred rule reuse");
            scopes.RecalculateForComparison();
            Check(scopes.GetBoundingClientRect("x").Width == w && scopes.GetBoundingClientRect("z").Width == 29, "environment recompute");
        }
        Console.WriteLine("G3 CSS custom properties PASS");
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("CSS variables: " + reason);
    }
}
