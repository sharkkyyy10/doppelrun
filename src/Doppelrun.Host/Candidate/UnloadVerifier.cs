using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Doppelrun.Host.Candidate;

/// <summary>Outcome of unloading a candidate.</summary>
/// <param name="Unloaded">The load context was collected.</param>
/// <param name="Passes">Garbage-collection passes it took (or 10 on a leak).</param>
/// <param name="Leak">The context is still alive after every pass; the next load is blocked until the process restarts.</param>
/// <param name="RootedTypes">On a leak, the first 20 types of the candidate context that are still loaded.</param>
public sealed record UnloadResult(bool Unloaded, int Passes, bool Leak, IReadOnlyList<string> RootedTypes);

/// <summary>Proves a candidate context was collected, holding it only through a weak reference.</summary>
internal static class UnloadVerifier
{
    public const int MaxPasses = 10;

    public static async Task<UnloadResult> VerifyAsync(WeakReference context, CancellationToken cancellationToken = default)
    {
        for (var pass = 1; pass <= MaxPasses; pass++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            if (!context.IsAlive)
            {
                return new UnloadResult(true, pass, false, []);
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        return new UnloadResult(false, MaxPasses, true, RootedTypes(context));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<string> RootedTypes(WeakReference reference)
    {
        if (reference.Target is not AssemblyLoadContext context)
        {
            return [];
        }

        var types = new List<string>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => AssemblyLoadContext.GetLoadContext(a) == context)
            .OrderBy(a => a.EntryPoint is null)
            .ThenBy(a => a.GetName().Name, StringComparer.Ordinal))
        {
            try
            {
                types.AddRange(assembly.GetTypes().Where(t => !t.IsNested && t.FullName is not null).Select(t => t.FullName!).Take(20 - types.Count));
            }
            catch (System.Reflection.ReflectionTypeLoadException)
            {
                // A partially loadable assembly still counts as rooted; its types are just not listed.
            }

            if (types.Count >= 20)
            {
                break;
            }
        }

        return types;
    }
}
