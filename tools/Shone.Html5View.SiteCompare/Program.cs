internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0) { Console.WriteLine("No sites supplied."); return 0; }
        foreach (var site in args) Console.WriteLine($"site={site} status=transport-not-configured");
        return 0;
    }
}
