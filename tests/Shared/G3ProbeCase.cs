using System.Security.Cryptography;
using System.Text;
using AwAUI;

namespace Shone.Html5;

// One source of input selection and verdicts for both independent probe processes.
internal sealed record G3ProbeCase(string Name, string Html)
{
    internal static G3ProbeCase? Select(string[] args) => args switch
    {
        ["--g3-tasks"] => new("tasks", G3TasksFixture.Html),
        ["--g3-semantics"] => new("semantics", G3SemanticsFixture.Html),
        ["--g3-responsive"] => new("responsive", G3ResponsiveFixture.Html),
        ["--g3-box"] => new("box", G3BoxFixture.Html),
        ["--g3-flex"] => new("flex", G3FlexFixture.Html),
        ["--g3-interaction"] => new("interaction", G3InteractionFixture.Html),
        ["--g3-images"] => new("images", G3ImagesFixture.Html),
        ["--g3-observers"] => new("observers", G3ObserversFixture.Html),
        ["--g3-canvas"] => new("canvas", G3CanvasFixture.Html),
        _ => null
    };

    internal bool HasSwatch => Name is "tasks" or "semantics" or "responsive" or "box" or "observers";

    internal void CheckPixels(Func<int,int,Color> sample)
    {
        if (Name == "flex") { G3FlexFixture.CheckPixels(sample); return; }
        if (Name == "interaction") { G3InteractionFixture.CheckPixels(sample); return; }
        if (Name == "images") { G3ImagesFixture.CheckPixels(sample); return; }
        if (Name == "canvas") { G3CanvasFixture.CheckPixels(sample); return; }
        if (!HasSwatch || sample(8,8) != Color.Parse("#2b8a5a")) throw new InvalidDataException($"{Name}: wrong marker");
        if (Name == "box" && (sample(27,50) != Color.Parse("#112233") || sample(2,108) != Color.Parse("#ff0000")))
            throw new InvalidDataException("Box border pixels");
    }

    internal void ReportInput()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Html);
        Console.WriteLine($"G3 {Name} input bytes={bytes.Length} sha256={Convert.ToHexString(SHA256.HashData(bytes))}");
    }

    internal void CheckResult(string value)
    {
        if (Name == "tasks")
        {
            G3TasksFixture.CheckResult(value);
            G3TasksFixture.CheckNegative();
        }
        else if (value != "PASS") throw new InvalidDataException($"G3 {Name} dynamic result: {value}");
    }
}
