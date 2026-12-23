using AwAUI;

namespace Shone.Html5;

internal static class G4NestingFixture
{
    internal const string Html = """
        <!doctype html><style id=sheet>
        body{margin:0}
        .card{position:absolute;left:10px;top:10px;width:100px;height:60px;background:red;color:white;
          .label, & > .direct{display:block;height:20px;background:blue}
          & > .direct{width:40px}
          .label{width:50px}
          background:green!important;
        }
        .card .label{background:#008000}
        .outsider{width:7px;height:7px;background:yellow}
        </style>
        <div class=card id=card><i class=label id=label></i><b class=direct id=direct></b></div>
        <div class='direct outsider' id=outsider></div><div id=out></div>
        """;

    internal static void CheckPixels(Func<int, int, Color> sample)
    {
        Check(sample(15, 15) == Color.Parse("#008000"), "parent declaration after nested rule must win");
        Check(sample(15, 25) == Color.Parse("#008000"), "nested selector-list descendant green");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("G4 nesting fixture: " + message);
    }
}
