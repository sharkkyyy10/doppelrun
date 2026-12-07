using Doppelrun.Contracts;

namespace Doppelrun.Core.Normalize;

/// <summary>Selects and normalises the response headers that take part in a diff.</summary>
public static class HeaderNormalizer
{
    /// <summary>Headers compared by default. Others (dates, trace ids, server banners) differ on every request.</summary>
    public static IReadOnlySet<string> DefaultAllowList { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "content-type", "content-language", "content-disposition", "content-encoding", "location", "cache-control",
        "allow", "vary", "www-authenticate",
    };

    /// <summary>
    /// Returns allow-listed headers as lower-case name to value, multiple values joined with <c>, </c>, sorted by name.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ForDiff(IEnumerable<Header> headers, IReadOnlySet<string>? allowList = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var allow = allowList ?? DefaultAllowList;
        return headers
            .Where(h => allow.Contains(h.Name))
            .GroupBy(h => h.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => KeyValuePair.Create(g.Key, string.Join(", ", g.Select(h => h.Value.Trim()))))
            .ToList();
    }
}
