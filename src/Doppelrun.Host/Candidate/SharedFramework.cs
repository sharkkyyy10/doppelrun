using System.Runtime.InteropServices;

namespace Doppelrun.Host.Candidate;

/// <summary>The assemblies of the running process's shared framework: loaded once in the default context and shared with candidates.</summary>
internal static class SharedFramework
{
    private static readonly string[] SelfContainedPrefixes =
    [
        "System.", "Microsoft.AspNetCore.", "Microsoft.Extensions.", "Microsoft.Net.", "Microsoft.Win32.", "Microsoft.VisualBasic",
        "Microsoft.CSharp", "Microsoft.JSInterop", "netstandard", "mscorlib", "WindowsBase",
    ];

    private static readonly Lazy<HashSet<string>> Names = new(Compute);

    /// <summary>True when <paramref name="simpleName"/> belongs to the shared framework.</summary>
    public static bool Contains(string simpleName) => Names.Value.Contains(simpleName);

    private static HashSet<string> Compute()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var sharedRoot = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", ".."));
        foreach (var path in tpa)
        {
            if (Path.GetFullPath(path).StartsWith(sharedRoot, StringComparison.Ordinal))
            {
                names.Add(Path.GetFileNameWithoutExtension(path));
            }
        }

        if (names.Count == 0)
        {
            // Self-contained app: the framework sits next to the app, so recognise it by name.
            foreach (var path in tpa)
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (SelfContainedPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }
}
