using System.Security.Cryptography;
using System.Text;

namespace Shone.Html5;

// One source of input selection and verdicts for both independent probe processes.
internal sealed record G3ProbeCase(string Name, string Html)
{
    internal static G3ProbeCase? Select(string[] args) => args switch
    {
        ["--g3-tasks"] => new("tasks", G3TasksFixture.Html),
        ["--g3-semantics"] => new("semantics", G3SemanticsFixture.Html),
        ["--g3-responsive"] => new("responsive", G3ResponsiveFixture.Html),
        _ => null
    };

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
