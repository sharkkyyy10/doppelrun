using System.Text;
using System.Text.RegularExpressions;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Diff;

/// <summary>How a value differs.</summary>
public enum ChangeKind
{
    /// <summary>Present on both sides with different values.</summary>
    Changed,

    /// <summary>Present only in the candidate.</summary>
    Added,

    /// <summary>Present only in the primary.</summary>
    Removed,
}

/// <summary>One structural difference between two JSON documents.</summary>
/// <param name="Path">Concrete path, for example <c>$.items[2].price</c>.</param>
/// <param name="Kind">How it differs.</param>
/// <param name="Primary">Canonical JSON of the primary's value, or <c>null</c> when absent.</param>
/// <param name="Candidate">Canonical JSON of the candidate's value, or <c>null</c> when absent.</param>
public sealed partial record JsonDifference(string Path, ChangeKind Kind, string? Primary, string? Candidate)
{
    /// <summary>The path with array indices replaced by <c>[*]</c>, used for grouping and noise masks.</summary>
    public string Pattern => ToPattern(Path);

    /// <summary>Replaces array indices in a path with <c>[*]</c>.</summary>
    public static string ToPattern(string path) => IndexPattern().Replace(path, "[*]");

    [GeneratedRegex(@"\[\d+\]")]
    private static partial Regex IndexPattern();
}

/// <summary>Structural diff of canonical JSON trees.</summary>
public static class JsonDiff
{
    /// <summary>
    /// Compares two documents. Objects are compared key by key; arrays by index, or as multisets when
    /// <paramref name="unorderedArrays"/> is set. Results are in path order.
    /// </summary>
    public static IReadOnlyList<JsonDifference> Compare(CanonicalNode? primary, CanonicalNode? candidate, bool unorderedArrays = false)
    {
        var diffs = new List<JsonDifference>();
        Walk("$", primary, candidate, unorderedArrays, diffs);
        return diffs;
    }

    private static void Walk(string path, CanonicalNode? a, CanonicalNode? b, bool unordered, List<JsonDifference> diffs)
    {
        if (a is null && b is null)
        {
            return;
        }

        if (a is null)
        {
            diffs.Add(new JsonDifference(path, ChangeKind.Added, null, b!.ToString()));
            return;
        }

        if (b is null)
        {
            diffs.Add(new JsonDifference(path, ChangeKind.Removed, a.ToString(), null));
            return;
        }

        if (a.Equals(b))
        {
            return;
        }

        if (a.Kind == JsonKind.Map && b.Kind == JsonKind.Map)
        {
            var left = a.Properties.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            var right = b.Properties.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
            foreach (var key in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
            {
                Walk(Member(path, key), left.GetValueOrDefault(key), right.GetValueOrDefault(key), unordered, diffs);
            }

            return;
        }

        if (a.Kind == JsonKind.Array && b.Kind == JsonKind.Array)
        {
            if (unordered)
            {
                CompareMultiset(path, a.Items, b.Items, diffs);
                return;
            }

            var n = Math.Max(a.Items.Count, b.Items.Count);
            for (var i = 0; i < n; i++)
            {
                Walk(Index(path, i), i < a.Items.Count ? a.Items[i] : null, i < b.Items.Count ? b.Items[i] : null, unordered, diffs);
            }

            return;
        }

        diffs.Add(new JsonDifference(path, ChangeKind.Changed, a.ToString(), b.ToString()));
    }

    private static void CompareMultiset(string path, IReadOnlyList<CanonicalNode> a, IReadOnlyList<CanonicalNode> b, List<JsonDifference> diffs)
    {
        var remaining = b.Select((node, i) => (node, i)).ToList();
        for (var i = 0; i < a.Count; i++)
        {
            var hit = remaining.FindIndex(r => r.node.Equals(a[i]));
            if (hit >= 0)
            {
                remaining.RemoveAt(hit);
            }
            else
            {
                diffs.Add(new JsonDifference(Index(path, i), ChangeKind.Removed, a[i].ToString(), null));
            }
        }

        foreach (var (node, i) in remaining)
        {
            diffs.Add(new JsonDifference(Index(path, i), ChangeKind.Added, null, node.ToString()));
        }
    }

    /// <summary>Appends an object member to a path: <c>.name</c> for simple names, <c>['odd name']</c> otherwise.</summary>
    public static string Member(string path, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var simple = key.Length > 0 && (char.IsLetter(key[0]) || key[0] == '_') && key.All(c => char.IsLetterOrDigit(c) || c == '_');
        if (simple)
        {
            return path + "." + key;
        }

        var sb = new StringBuilder(path).Append("['");
        foreach (var c in key)
        {
            sb.Append(c is '\'' or '\\' ? "\\" + c : c.ToString());
        }

        return sb.Append("']").ToString();
    }

    private static string Index(string path, int i) => path + "[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
}
