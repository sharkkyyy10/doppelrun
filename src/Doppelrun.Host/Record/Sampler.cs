using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Doppelrun.Host.Record;

/// <summary>Deterministic sampling: a seeded 64-bit FNV-1a hash of the trace id decides, so the same trace always gets the same answer.</summary>
public static class Sampler
{
    /// <summary>True when the request with <paramref name="traceId"/> falls inside <paramref name="rate"/>.</summary>
    public static bool ShouldSample(string traceId, double rate, ulong seed = 0)
    {
        ArgumentNullException.ThrowIfNull(traceId);
        if (rate <= 0)
        {
            return false;
        }

        if (rate >= 1)
        {
            return true;
        }

        var unit = (Fnv1a(seed, traceId) >> 11) * (1.0 / (1UL << 53));
        return unit < rate;
    }

    /// <summary>
    /// The request's trace id: from a valid W3C <c>traceparent</c> header, else the current activity, else the
    /// connection-level trace identifier.
    /// </summary>
    public static string TraceId(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var header = context.Request.Headers.TraceParent.ToString();
        if (header.Length >= 55 && header[2] == '-' && header[35] == '-')
        {
            var id = header.Substring(3, 32);
            if (id.All(Uri.IsHexDigit) && id.Any(c => c != '0'))
            {
                return id;
            }
        }

        return Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier;
    }

    private static ulong Fnv1a(ulong seed, string text)
    {
        var hash = 14695981039346656037UL ^ seed;
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            hash ^= b;
            hash *= 1099511628211UL;
        }

        return hash;
    }
}
