using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace Shone.Html5;

// Inspect the built files without loading the demo, the WebView runtime or any target assembly.
internal static class BuildAudit
{
    private const string JauntCommit = "61d274150c98f27ff520033c2473bd24eff73bd5";

    internal static void Run(string output)
    {
        if (File.ReadAllText(Path.Combine(output, "revision.txt")).Trim() != JauntCommit ||
            !string.IsNullOrWhiteSpace(File.ReadAllText(Path.Combine(output, "changes.txt"))))
            throw new InvalidDataException("A clean, pinned Jaunt.X checkout is required for the baseline.");

        string demo = Path.Combine(output, "demo");
        foreach (string file in new[] { "Shone.DemoBrowser.exe", "Shone.DemoBrowser.dll", "Shone.WebBrowser.dll",
                     "Shone.Html5View.dll", "Shone.Html5.dll",
                     "Acornima.dll", "Jaunt.dll", "Jaunt.LICENSE.txt", "Jaunt.THIRD_PARTY_NOTICES.md", "AwAUI.Canvas2D.LICENSE.txt",
                     "SimdCodecs/SimdCodecs.LICENSE.txt", "Sdcb.SimdCodecs.Tiff.dll", "Sdcb.SimdCodecs.Pnm.dll",
                     "Sdcb.SimdCodecs.Jpeg2000.dll", "Sdcb.SimdCodecs.Qoi.dll",
                     "SharpH26X.dll", "SharpMP4Common.dll", "Movie/SharpH26X.LICENSE.txt" })
            if (!File.Exists(Path.Combine(demo, file))) throw new FileNotFoundException(file);
        foreach (string path in Directory.EnumerateFiles(demo, "*.dll", SearchOption.AllDirectories))
        {
            string file = Path.GetFileName(path);
            if (file.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase) ||
                file.Equals("Jaunt.Jit.dll", StringComparison.OrdinalIgnoreCase) ||
                file is "AwAUI.Canvas2D.dll" or "Jaunt.Generators.dll" or "SharpMP4.dll")
                throw new InvalidDataException($"Unexpected runtime dependency: {file}");
        }

        string[] projects = ["src/Shone.Html5", "src/Shone.Html5View", "src/Shone.WebBrowser", "samples/Shone.DemoBrowser",
            "tools/Shone.Html5.GpuProbe", "tools/Shone.Html5.WebViewProbe", "tests/Shone.Html5.Checks",
            "tests/Shone.Html5View.Tests", "tests/Shone.Html5View.AwAUI.Tests",
            "tools/Shone.Html5View.HtmlDiff", "tools/Shone.Html5View.SiteCompare",
            "external/Jaunt.X/src/Jaunt", "external/Jaunt.X/src/Jaunt.Generators"];
        using var evidence = File.CreateText(Path.Combine(output, "packages.tsv"));
        foreach (string project in projects)
        {
            string id = Path.GetFileName(project);
            if (id.StartsWith("Shone.", StringComparison.Ordinal)) CheckTypes(project, id);
            using var assets = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(project, "obj/project.assets.json")));
            foreach (var framework in assets.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject())
            {
                bool direct = framework.Value.TryGetProperty("dependencies", out var dependencies);
                if ((direct && dependencies.TryGetProperty("SharpH26X", out _)) != (id == "Shone.Html5View") ||
                    direct && dependencies.TryGetProperty("SharpMP4Common", out _))
                    throw new InvalidDataException($"Unexpected direct video package references in {id}");
            }
            foreach (var library in assets.RootElement.GetProperty("libraries").EnumerateObject())
            {
                // The optional JIT can also enter as a project reference, not just a package.
                if (library.Name.StartsWith("Jaunt.Jit/", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Unexpected JIT dependency in {id}: {library.Name}");
                if (library.Value.GetProperty("type").GetString() != "package") continue;
                if (!Allowed(id, library.Name)) throw new InvalidDataException($"Unexpected package in {id}: {library.Name}");
                evidence.WriteLine($"{id}\t{library.Name}\t{library.Value.GetProperty("sha512").GetString()}");
            }
        }
        Console.WriteLine("PASS: pinned sources, package graph, namespaces, demo outputs and notices.");
    }

    private static bool Allowed(string id, string package) => package switch
    {
        "Microsoft.NET.ILLink.Tasks/11.0.0" or "Acornima/1.9.1" => true,
        "SharpH26X/0.5.0" or "SharpMP4Common/0.5.0" or
        "Sdcb.SimdCodecs.Tiff/2.1.0" or "Sdcb.SimdCodecs.Jpeg2000/2.1.0" or
        "Sdcb.SimdCodecs.Qoi/2.1.0" or "Sdcb.SimdCodecs.Pnm/2.1.0" or
        "Sdcb.SimdCodecs.Abstractions/2.1.0" or "Sdcb.SimdCodecs.Color.Icc/2.1.0" or
        "Sdcb.SimdCodecs.Png/2.1.0" or "Sdcb.SimdCodecs.Jpeg/2.1.0" =>
            id is "Shone.Html5View" or "Shone.WebBrowser" or "Shone.DemoBrowser" or "Shone.Html5.Checks" or
                "Shone.Html5.GpuProbe" or "Shone.Html5View.Tests" or "Shone.Html5View.AwAUI.Tests" or
                "Shone.Html5View.HtmlDiff" or "Shone.Html5View.SiteCompare",
        "Microsoft.CodeAnalysis.CSharp/4.8.0" or "Microsoft.CodeAnalysis.Common/4.8.0" or
        "Microsoft.CodeAnalysis.Analyzers/3.3.4" or "System.Collections.Immutable/7.0.0" or
        "System.Reflection.Metadata/7.0.0" or "System.Runtime.CompilerServices.Unsafe/6.0.0" => id == "Jaunt.Generators",
        _ => package.StartsWith("AwAUI.", StringComparison.Ordinal) && package.EndsWith("/0.3.24", StringComparison.Ordinal) &&
             !package.StartsWith("AwAUI.Canvas2D/", StringComparison.Ordinal) &&
             (!package.StartsWith("AwAUI.WebView", StringComparison.Ordinal) ||
              id is "Shone.Html5.WebViewProbe" or "Shone.WebBrowser" or "Shone.DemoBrowser" or "Shone.Html5.Checks")
    };

    private static void CheckTypes(string project, string id)
    {
        using var file = File.OpenRead(Path.Combine(project, "bin/Release/net11.0", id + ".dll"));
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        bool foundView = false;
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            string name = metadata.GetString(type.Name);
            if (type.IsNested || name.StartsWith('<')) continue;
            string ns = metadata.GetString(type.Namespace);
            // AwAUI.Desktop.Windows injects this exact class through buildTransitive.
            if (id is "Shone.DemoBrowser" or "Shone.WebBrowser" or "Shone.Html5.WebViewProbe" or "Shone.Html5.GpuProbe" or "Shone.Html5.Checks" &&
                ns == "AwAUI.Desktop.Windows" && name == "WindowsDesktopBootstrap") continue;
            if (ns == "Shone" && (id, name) is
                ("Shone.WebBrowser", "WebViewer" or "WebBrowser" or "WebDialog") or
                ("Shone.DemoBrowser", "DemoBrowser" or "DemoBrowserApp" or "DemoApplication") or
                ("Shone.Html5.Checks", "DemoBrowser")) continue;
            if ((id, ns) is ("Shone.Html5View.Tests", "Shone.Html5View.Tests") or
                ("Shone.Html5View.HtmlDiff", "Shone.Html5View.HtmlDiff") or
                ("Shone.Html5View.SiteCompare", "Shone.Html5.SiteCompare")) continue;
            if (id == "Shone.Html5View" && ns == "Shone" && name == "Html5View") foundView = true;
            else if (id == "Shone.Html5View" && ns == "Shone" && name is "Html5Viewer" or "Html5View") { }
            else if (ns != "Shone.Html5") throw new InvalidDataException($"Unexpected type in {id}: {ns}.{name}");
        }
        if (id == "Shone.Html5View" && !foundView) throw new InvalidDataException("Missing Shone.Html5View");
    }
}
