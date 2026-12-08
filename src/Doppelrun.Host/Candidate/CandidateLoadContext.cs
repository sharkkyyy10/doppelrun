using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Doppelrun.Host.Candidate;

/// <summary>
/// A collectible load context for one candidate build. Only <c>Doppelrun.Contracts</c>, the shared framework and the
/// configured shared drivers come from the default context; everything else (the app, EF Core, NuGet libraries,
/// <c>Doppelrun.Twin</c>) resolves from the candidate directory.
/// </summary>
internal sealed class CandidateLoadContext : AssemblyLoadContext
{
    private const string ContractsName = "Doppelrun.Contracts";
    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _directory;
    private readonly string _entryPath;
    private readonly IReadOnlyList<string> _sharedAssemblies;

    public CandidateLoadContext(string name, string entryPath, IReadOnlyList<string> sharedAssemblies)
        : base(name, isCollectible: true)
    {
        _entryPath = entryPath;
        _directory = Path.GetDirectoryName(entryPath)!;
        _resolver = new AssemblyDependencyResolver(entryPath);
        _sharedAssemblies = sharedAssemblies;
    }

    /// <summary>Path of the candidate's entry assembly.</summary>
    public string EntryPath => _entryPath;

    /// <summary>True when <paramref name="name"/> matches one of <paramref name="patterns"/> (exact, or a prefix ending in <c>*</c>).</summary>
    public static bool Matches(string name, IEnumerable<string> patterns) => patterns.Any(p =>
        p.EndsWith('*') ? name.StartsWith(p[..^1], StringComparison.OrdinalIgnoreCase) : string.Equals(name, p, StringComparison.OrdinalIgnoreCase));

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (name is null || name == ContractsName || SharedFramework.Contains(name))
        {
            return null;
        }

        if (Matches(name, _sharedAssemblies))
        {
            SharedAssemblyResolver.Register(_entryPath);
            return Default.LoadFromAssemblyName(assemblyName);
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        if (path is null)
        {
            var local = Path.Combine(_directory, name + ".dll");
            path = File.Exists(local) ? local : null;
        }

        return path is null ? null : LoadFromAssemblyPath(path);
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }
}

/// <summary>
/// Resolves shared drivers (loaded in the default context) from candidate directories when the primary does not have them.
/// It keeps only directory paths: a handler capturing a candidate context would keep that context alive forever.
/// </summary>
internal static class SharedAssemblyResolver
{
    private static readonly Lock Gate = new();
    private static readonly List<string> EntryPaths = [];
    private static bool _hooked;

    public static void Register(string entryPath)
    {
        lock (Gate)
        {
            if (!EntryPaths.Contains(entryPath, StringComparer.Ordinal))
            {
                EntryPaths.Add(entryPath);
            }

            if (_hooked)
            {
                return;
            }

            _hooked = true;
            AssemblyLoadContext.Default.Resolving += ResolveManaged;
            AssemblyLoadContext.Default.ResolvingUnmanagedDll += ResolveNative;
        }
    }

    /// <summary>Forgets a candidate that is being unloaded, so its directory is never searched again.</summary>
    public static void Unregister(string entryPath)
    {
        lock (Gate)
        {
            EntryPaths.Remove(entryPath);
        }
    }

    /// <summary>Registered candidates, newest first.</summary>
    private static string[] Snapshot()
    {
        lock (Gate)
        {
            return [.. EntryPaths.Where(File.Exists).Reverse()];
        }
    }

    private static Assembly? ResolveManaged(AssemblyLoadContext context, AssemblyName name)
    {
        foreach (var entry in Snapshot())
        {
            var path = new AssemblyDependencyResolver(entry).ResolveAssemblyToPath(name);
            if (path is not null)
            {
                return context.LoadFromAssemblyPath(path);
            }
        }

        return null;
    }

    private static IntPtr ResolveNative(Assembly assembly, string name)
    {
        foreach (var entry in Snapshot())
        {
            var path = new AssemblyDependencyResolver(entry).ResolveUnmanagedDllToPath(name);
            if (path is not null)
            {
                return NativeLibrary.Load(path);
            }
        }

        return IntPtr.Zero;
    }
}
