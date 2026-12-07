using System.Text;

namespace Doppelrun.Core.Normalize;

/// <summary>Normalises URLs for matching: lower-case host, explicit non-default port, path, and query sorted by key then value.</summary>
public static class UrlNormalizer
{
    /// <summary>Normalises an absolute or relative URL. The scheme, user info and fragment are dropped.</summary>
    public static string Normalize(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            uri = new Uri(new Uri("http://relative.invalid"), url);
        }

        return Normalize(uri);
    }

    /// <summary>Normalises an absolute URI.</summary>
    public static string Normalize(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var sb = new StringBuilder();
        if (uri.Host != "relative.invalid")
        {
            sb.Append(uri.Host.ToLowerInvariant());
            if (!uri.IsDefaultPort)
            {
                sb.Append(':').Append(uri.Port);
            }
        }

        sb.Append(uri.AbsolutePath.Length == 0 ? "/" : uri.AbsolutePath);
        var query = SortedQuery(uri.Query);
        if (query.Length > 0)
        {
            sb.Append('?').Append(query);
        }

        return sb.ToString();
    }

    /// <summary>Sorts a query string (with or without the leading <c>?</c>) by key, then value, ordinally.</summary>
    public static string SortedQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p =>
            {
                var i = p.IndexOf('=', StringComparison.Ordinal);
                return i < 0 ? (Key: p, Value: string.Empty, HasValue: false) : (Key: p[..i], Value: p[(i + 1)..], HasValue: true);
            })
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ThenBy(p => p.Value, StringComparer.Ordinal)
            .Select(p => p.HasValue ? $"{p.Key}={p.Value}" : p.Key);
        return string.Join('&', parts);
    }
}
