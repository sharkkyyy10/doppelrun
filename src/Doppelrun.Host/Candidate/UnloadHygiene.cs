using System.Collections;
using System.Diagnostics.Metrics;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.Loader;

namespace Doppelrun.Host.Candidate;

/// <summary>
/// Releases the references that process-wide registries in the shared framework keep to candidate code, so the
/// collectible context can actually be collected. Each item was found with a heap dump of a leaking candidate.
/// </summary>
internal static class UnloadHygiene
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private const BindingFlags AnyStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Runs before <see cref="AssemblyLoadContext.Unload"/>.</summary>
    public static void BeforeUnload(AssemblyLoadContext context)
    {
        if (context is CandidateLoadContext candidate)
        {
            SharedAssemblyResolver.Unregister(candidate.EntryPath);
        }

        DisposeMeters(context);
        DisposeEventSources(context);
        ScrubParameterBindingCaches(context);
    }

    /// <summary>Runs after <see cref="AssemblyLoadContext.Unload"/>: the runtime's own hot-reload cache resets.</summary>
    public static void AfterUnload()
    {
        foreach (var assembly in AssemblyLoadContext.Default.Assemblies)
        {
            IEnumerable<MetadataUpdateHandlerAttribute> handlers;
            try
            {
                handlers = assembly.GetCustomAttributes<MetadataUpdateHandlerAttribute>();
            }
            catch (Exception e) when (e is FileNotFoundException or TypeLoadException or CustomAttributeFormatException)
            {
                continue;
            }

            foreach (var handler in handlers)
            {
                try
                {
                    handler.HandlerType.GetMethod("ClearCache", AnyStatic, [typeof(Type[])])?.Invoke(null, [null]);
                }
                catch (TargetInvocationException)
                {
                    // A handler failing to clear its cache only costs memory, never correctness.
                }
            }
        }
    }

    /// <summary>
    /// Disposes meters whose instruments call back into the candidate (EF Core's static meter, for example):
    /// the global meter list would otherwise keep the context alive.
    /// </summary>
    internal static void DisposeMeters(AssemblyLoadContext context)
    {
        var owned = new HashSet<Meter>();
        using (var listener = new MeterListener())
        {
            listener.InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter is { } meter && (Owns(context, meter) || Owns(context, instrument)))
                {
                    owned.Add(meter);
                }
            };
            listener.Start();
        }

        foreach (var meter in owned)
        {
            meter.Dispose();
        }
    }

    /// <summary>Disposes event sources defined in the candidate (EF Core's, for example).</summary>
    internal static void DisposeEventSources(AssemblyLoadContext context)
    {
        foreach (var source in EventSource.GetSources())
        {
            if (AssemblyLoadContext.GetLoadContext(source.GetType().Assembly) == context)
            {
                source.Dispose();
            }
        }
    }

    /// <summary>
    /// Removes entries keyed by candidate types from ASP.NET Core's static <c>ParameterBindingMethodCache</c>
    /// (compiled into several framework assemblies), which minimal APIs fill for every parameter type.
    /// </summary>
    internal static void ScrubParameterBindingCaches(AssemblyLoadContext context)
    {
        foreach (var assembly in AssemblyLoadContext.Default.Assemblies.Where(a => a.GetName().Name?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true))
        {
            Type? cacheType;
            try
            {
                cacheType = assembly.GetType("Microsoft.AspNetCore.Http.ParameterBindingMethodCache", throwOnError: false);
            }
            catch (Exception e) when (e is FileNotFoundException or TypeLoadException)
            {
                continue;
            }

            if (cacheType is null)
            {
                continue;
            }

            foreach (var field in cacheType.GetFields(AnyStatic))
            {
                var value = field.GetValue(null);
                if (value is not null && value.GetType().IsGenericType && value.GetType().GetGenericTypeDefinition() == typeof(Lazy<>))
                {
                    var lazy = value.GetType();
                    value = (bool)lazy.GetProperty(nameof(Lazy<object>.IsValueCreated))!.GetValue(value)! ? lazy.GetProperty(nameof(Lazy<object>.Value))!.GetValue(value) : null;
                }

                if (value is not null && value.GetType() == cacheType)
                {
                    RemoveCandidateKeys(value, context);
                }
            }
        }
    }

    private static void RemoveCandidateKeys(object cache, AssemblyLoadContext context)
    {
        foreach (var field in cache.GetType().GetFields(AnyInstance))
        {
            if (field.GetValue(cache) is not IDictionary dictionary)
            {
                continue;
            }

            var dead = new List<object>();
            foreach (var key in dictionary.Keys)
            {
                if (key is Type t && AssemblyLoadContext.GetLoadContext(t.Assembly) == context)
                {
                    dead.Add(key);
                }
            }

            foreach (var key in dead)
            {
                dictionary.Remove(key);
            }
        }
    }

    private static bool Owns(AssemblyLoadContext context, object target)
    {
        if (AssemblyLoadContext.GetLoadContext(target.GetType().Assembly) == context)
        {
            return true;
        }

        for (var t = target.GetType(); t is not null; t = t.BaseType)
        {
            foreach (var field in t.GetFields(AnyInstance))
            {
                if (field.GetValue(target) is Delegate d && d.GetInvocationList().Any(x =>
                    AssemblyLoadContext.GetLoadContext(x.Method.Module.Assembly) == context
                    || (x.Target is not null && AssemblyLoadContext.GetLoadContext(x.Target.GetType().Assembly) == context)))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
