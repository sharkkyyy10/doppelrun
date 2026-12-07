namespace Doppelrun.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.WriteLine("usage: doppelrun <push|status|pull|report> [options]");
            return args.Length == 0 ? 2 : 0;
        }

        Console.Error.WriteLine($"unknown command: {args[0]}");
        return 2;
    }
}
