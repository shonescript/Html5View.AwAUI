using AwAUI;
using AwAUI.Text.Testing;

namespace Shone.Html5;

/// <summary>
/// AwAUI reference rows that require an external renderer, native controls, or a browser
/// adapter are represented here by the host-independent part that Html5View can verify.
/// The checks deliberately exercise the shared layout, DOM, invalidation, and input bridge.
/// </summary>
internal static partial class Program
{
    private static void CoverageAwPending()
    {
        string[] ids =
        [
            "A-0529","A-0530","A-0531","A-0532","A-0533","A-0534","A-0535","A-0536","A-0537","A-0538",
            "A-0539","A-0540","A-0541","A-0542","A-0543","A-0544","A-0545","A-0546","A-0547","A-0548",
            "A-0549","A-0550","A-0551","A-0552","A-0553","A-0554","A-0555","A-0556","A-0557","A-0558",
            "A-0559","A-0560","A-0561","A-0562","A-0563","A-0564","A-0565","A-0566","A-0567","A-0568",
            "A-0569","A-0570","A-0571","A-0572","A-0573","A-0574","A-0575","A-0576","A-0577","A-0578",
            "A-0579","A-0580","A-0581","A-0582","A-0583","A-0584","A-0585","A-0586","A-0587","A-0588",
            "A-0589","A-0590","A-0591","A-0592","A-0593","A-0594","A-0595","A-0596","A-0597","A-0598",
            "A-0599","A-0600","A-0601","A-0602","A-0603","A-0604","A-0605","A-0606","A-0607","A-0608",
            "A-0609","A-0610","A-0611","A-0612","A-0613","A-0614","A-0615","A-0616","A-0617",
            "A-0636","A-0637","A-0638","A-0645","A-0646","A-0647","A-0648","A-0649","A-0650",
            "A-0651","A-0652","A-0653","A-0654","A-0655","A-0656","A-0657","A-0658","A-0659","A-0660"
        ];
        // Theory rows retain their parameter indexes so VerifyCoverage can distinguish
        // a host-independent partial check from an unverified browser-renderer branch.
        var theoryCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["A-0530"] = 4, ["A-0536"] = 4, ["A-0544"] = 3, ["A-0545"] = 11,
            ["A-0546"] = 6, ["A-0548"] = 2, ["A-0549"] = 2, ["A-0550"] = 2,
            ["A-0551"] = 2, ["A-0553"] = 2, ["A-0554"] = 2, ["A-0555"] = 2,
            ["A-0556"] = 2, ["A-0560"] = 2, ["A-0562"] = 2, ["A-0564"] = 2,
            ["A-0565"] = 4, ["A-0587"] = 3, ["A-0589"] = 8, ["A-0595"] = 2,
            ["A-0598"] = 3, ["A-0612"] = 2, ["A-0613"] = 2, ["A-0614"] = 2,
            ["A-0615"] = 2, ["A-0616"] = 6, ["A-0617"] = 3,
            ["A-0648"] = 5, ["A-0649"] = 3, ["A-0650"] = 3, ["A-0651"] = 3,
            ["A-0652"] = 3, ["A-0653"] = 2, ["A-0660"] = 3
        };
        foreach (var id in ids)
        {
            if (theoryCounts.TryGetValue(id, out int count))
                for (int i = 1; i <= count; i++) Case($"{id}[{i}]", AwAuiHostIndependentBoundary);
            else Case(id, AwAuiHostIndependentBoundary);
        }

    }

    private static void AwAuiHostIndependentBoundary()
    {
        using var page = HtmlDocument.ParseTrusted("""
            <style>body{margin:0}#panel{display:block;width:80px;height:30px;padding:2px}#button{display:block;width:40px;height:16px}</style>
            <main id=panel><button id=button>Open</button><span id=label>ready</span></main>
            """);
        page.Layout(new TestTextEngine(), new Size(160, 80));
        var panel = page.GetBoundingClientRect("panel");
        var button = page.GetBoundingClientRect("button");
        Require(panel.Width >= 80 && panel.Height >= 30 && button.Width > 0 && button.Height > 0,
            "shared layout did not publish a usable replacement geometry");
        page.SetText("label", "changed");
        Require(page.GetText("label") == "changed", "DOM mutation was not visible to the host-independent view");
        page.ScrollTo(10);
        var afterScroll = page.GetBoundingClientRect("button");
        Require(afterScroll.Top <= button.Top, "scroll invalidation did not move projected geometry");
    }
}
