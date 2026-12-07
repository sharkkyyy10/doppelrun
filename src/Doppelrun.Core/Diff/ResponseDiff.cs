using System.Globalization;
using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Diff;

/// <summary>Where in a response a difference was found.</summary>
public enum ResponsePart
{
    /// <summary>The status code.</summary>
    Status,

    /// <summary>An allow-listed header.</summary>
    Header,

    /// <summary>The body (a JSON path, or the whole body when it is not JSON).</summary>
    Body,
}

/// <summary>A difference between two responses.</summary>
/// <param name="Part">Status, header or body.</param>
/// <param name="Path">JSON path for bodies, header name for headers, <c>status</c> for the status.</param>
/// <param name="Kind">How it differs.</param>
/// <param name="Primary">The primary's value.</param>
/// <param name="Candidate">The candidate's value.</param>
public sealed record ResponseDifference(ResponsePart Part, string Path, ChangeKind Kind, string? Primary, string? Candidate)
{
    /// <summary>Grouping key, for example <c>body $[*].currency added</c>.</summary>
    public string Signature => $"{Part.ToString().ToLowerInvariant()} {JsonDifference.ToPattern(Path)} {Kind.ToString().ToLowerInvariant()}";
}

/// <summary>Compares two responses: status, allow-listed headers and a structural JSON diff of the body.</summary>
public static class ResponseDiff
{
    /// <summary>Compares <paramref name="primary"/> with <paramref name="candidate"/>.</summary>
    public static IReadOnlyList<ResponseDifference> Compare(
        WireResponse primary,
        WireResponse candidate,
        bool unorderedArrays = false,
        IReadOnlySet<string>? headerAllowList = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(candidate);
        var diffs = new List<ResponseDifference>();
        if (primary.Status != candidate.Status)
        {
            diffs.Add(new ResponseDifference(
                ResponsePart.Status,
                "status",
                ChangeKind.Changed,
                primary.Status.ToString(CultureInfo.InvariantCulture),
                candidate.Status.ToString(CultureInfo.InvariantCulture)));
        }

        var left = HeaderNormalizer.ForDiff(primary.Headers, headerAllowList).ToDictionary(h => h.Key, h => h.Value, StringComparer.Ordinal);
        var right = HeaderNormalizer.ForDiff(candidate.Headers, headerAllowList).ToDictionary(h => h.Key, h => h.Value, StringComparer.Ordinal);
        foreach (var name in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
        {
            var a = left.GetValueOrDefault(name);
            var b = right.GetValueOrDefault(name);
            if (!string.Equals(a, b, StringComparison.Ordinal))
            {
                var kind = a is null ? ChangeKind.Added : b is null ? ChangeKind.Removed : ChangeKind.Changed;
                diffs.Add(new ResponseDifference(ResponsePart.Header, name, kind, a, b));
            }
        }

        var pj = CanonicalJson.TryParse(primary.Body);
        var cj = CanonicalJson.TryParse(candidate.Body);
        if ((pj is not null || primary.Body.IsEmpty) && (cj is not null || candidate.Body.IsEmpty))
        {
            diffs.AddRange(JsonDiff.Compare(pj, cj, unorderedArrays)
                .Select(d => new ResponseDifference(ResponsePart.Body, d.Path, d.Kind, d.Primary, d.Candidate)));
        }
        else if (!primary.Body.Span.SequenceEqual(candidate.Body.Span))
        {
            diffs.Add(new ResponseDifference(ResponsePart.Body, "$", ChangeKind.Changed, Preview(primary.Body), Preview(candidate.Body)));
        }

        return diffs;
    }

    /// <summary>UTF-8 text of a body truncated to <paramref name="max"/> characters.</summary>
    public static string Preview(ReadOnlyMemory<byte> body, int max = 2048)
    {
        var text = Encoding.UTF8.GetString(body.Span);
        return text.Length <= max ? text : text[..max] + "…";
    }
}
