using Shone.Html5;

if (args.Length == 0) { Console.Error.WriteLine("Usage: Shone.Html5View.HtmlDiff <html-file>"); return 2; }
var source = File.ReadAllText(args[0]);
using var document = HtmlDocument.Parse(source);
Console.WriteLine($"nodes={document.NodeCount}");
return 0;
