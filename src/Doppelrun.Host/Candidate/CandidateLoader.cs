using System.Reflection;
using System.Runtime.CompilerServices;
using Doppelrun.Contracts;

namespace Doppelrun.Host.Candidate;

/// <summary>A candidate (or control twin) running in its own collectible load context.</summary>
internal sealed class LoadedCandidate
{
    private CandidateLoadContext? _context;

    public LoadedCandidate(string label, string? sha, string directory, CandidateLoadContext context, ICandidate instance)
    {
        Label = label;
        Sha = sha;
        Directory = directory;
        _context = context;
        Instance = instance;
        ContextReference = new WeakReference(context);
        LoadedAt = DateTimeOffset.UtcNow;
    }

    public string Label { get; }

    public string? Sha { get; }

    public string Directory { get; }

    public DateTimeOffset LoadedAt { get; }

    public ICandidate? Instance { get; private set; }

    public WeakReference ContextReference { get; }

    /// <summary>Stops the host, releases framework registries, unloads the context and verifies it was collected.</summary>
    public async Task<UnloadResult> UnloadAsync(CancellationToken cancellationToken = default)
    {
        // Locals of an async method live on in its state machine; clear this one so it cannot keep
        // the candidate's host object (a candidate-context type) alive while the context is verified.
        var instance = Instance;
        Instance = null;
        if (instance is not null)
        {
            await instance.DisposeAsync().ConfigureAwait(false);
            instance = null;
        }

        ReleaseContext();
        return await UnloadVerifier.VerifyAsync(ContextReference, cancellationToken).ConfigureAwait(false);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReleaseContext()
    {
        if (_context is null)
        {
            return;
        }

        UnloadHygiene.BeforeUnload(_context);
        _context.Unload();
        _context = null;
        UnloadHygiene.AfterUnload();
    }
}

/// <summary>Loads candidate builds into collectible contexts and starts them through <c>Doppelrun.Twin</c>.</summary>
internal sealed class CandidateLoader(DoppelrunOptions options, string environmentName)
{
    // Starting a host briefly touches process-wide state (AppContext base directory, an environment variable),
    // so starts are serialised across every loader in the process.
    private static readonly SemaphoreSlim StartGate = new(1, 1);

    /// <summary>Checks that <paramref name="directory"/> is a <c>dotnet publish</c> output for <paramref name="entry"/>.</summary>
    public static string EntryPath(string directory, string entry)
    {
        var name = Path.GetFileName(entry);
        if (name != entry || !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            throw new CandidateLoadException("not_publish_output", $"entry must be a .dll file name, got '{entry}'");
        }

        var path = Path.Combine(directory, name);
        var stem = Path.Combine(directory, Path.GetFileNameWithoutExtension(name));
        if (!File.Exists(path) || !File.Exists(stem + ".deps.json") || !File.Exists(stem + ".runtimeconfig.json"))
        {
            throw new CandidateLoadException("not_publish_output", $"{name}, its .deps.json and .runtimeconfig.json must all be present (use dotnet publish)");
        }

        return path;
    }

    /// <summary>Loads and starts the build in <paramref name="directory"/>. Throws <see cref="CandidateLoadException"/> on failure.</summary>
    public async Task<LoadedCandidate> LoadAsync(string directory, string entry, string label, string? sha, CancellationToken cancellationToken)
    {
        var entryPath = EntryPath(directory, entry);
        TwinBundle.Ensure(directory);
        await StartGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var context = new CandidateLoadContext($"doppelrun:{label}", entryPath, [.. options.SharedAssemblies]);
            var settings = new CandidateSettings
            {
                ContentRoot = directory,
                Environment = environmentName,
                Configuration = new Dictionary<string, string?>(options.CandidateConfiguration, StringComparer.OrdinalIgnoreCase),
                StartupTimeout = options.StartupTimeout,
            };
            ICandidate? instance = null;
            Exception? failure = null;
            try
            {
                instance = await StartAsync(context, entryPath, settings, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // Only strings survive: the exception may hold objects of the candidate context.
                failure = e is OperationCanceledException ? e : Describe(e);
            }

            if (failure is not null)
            {
                // Release, then forget the context before awaiting verification: a local that is still set would be
                // kept by this method's state machine and keep the context alive.
                var reference = Release(context);
                context = null!;
                var unload = await UnloadVerifier.VerifyAsync(reference, CancellationToken.None).ConfigureAwait(false);
                if (unload.Leak)
                {
                    throw new CandidateLoadException(
                        "blocked_by_leak",
                        $"{failure.Message}; the failed candidate could not be unloaded (still rooted: {string.Join(", ", unload.RootedTypes.Take(5))})");
                }

                throw failure;
            }

            return new LoadedCandidate(label, sha, directory, context, instance!);
        }
        finally
        {
            StartGate.Release();
        }
    }

    private static async Task<ICandidate> StartAsync(CandidateLoadContext context, string entryPath, CandidateSettings settings, CancellationToken cancellationToken)
    {
        Task<ICandidate> start;
        using (context.EnterContextualReflection())
        {
            var entryAssembly = context.LoadFromAssemblyPath(entryPath);
            var twin = context.LoadFromAssemblyName(new AssemblyName("Doppelrun.Twin"));
            var method = twin.GetType("Doppelrun.Twin.CandidateHost", throwOnError: true)!
                .GetMethod("StartAsync", BindingFlags.Public | BindingFlags.Static)!;
            start = (Task<ICandidate>)method.Invoke(null, [entryAssembly, settings, cancellationToken])!;
        }

        return await start.ConfigureAwait(false);
    }

    /// <summary>
    /// Turns any start failure into a host-side exception carrying only strings: an exception object created in the
    /// candidate context would keep that context alive.
    /// </summary>
    private static CandidateLoadException Describe(Exception e)
    {
        var root = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
        return root is CandidateLoadException c
            ? new CandidateLoadException(c.Reason, c.Message)
            : new CandidateLoadException("startup_failed", $"{root.GetType().FullName}: {root.Message}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Release(CandidateLoadContext context)
    {
        UnloadHygiene.BeforeUnload(context);
        context.Unload();
        UnloadHygiene.AfterUnload();
        return new WeakReference(context);
    }
}
