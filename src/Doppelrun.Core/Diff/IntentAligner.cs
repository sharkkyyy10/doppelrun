using Doppelrun.Contracts;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Diff;

/// <summary>Outcome of aligning one intent.</summary>
public enum AlignOp
{
    /// <summary>Same statement shape and the same values.</summary>
    Same,

    /// <summary>Same statement shape, different values.</summary>
    Changed,

    /// <summary>Only the candidate makes it.</summary>
    Added,

    /// <summary>Only the primary makes it.</summary>
    Removed,
}

/// <summary>One step of an intent alignment.</summary>
/// <param name="Op">Outcome.</param>
/// <param name="Primary">The primary's intent, or <c>null</c> when added.</param>
/// <param name="Candidate">The candidate's intent, or <c>null</c> when removed.</param>
/// <param name="Changes">Per-field value changes, for <see cref="AlignOp.Changed"/>.</param>
public sealed record AlignedIntent(AlignOp Op, Intent? Primary, Intent? Candidate, IReadOnlyList<FieldChange> Changes)
{
    /// <summary>The intent that exists on at least one side.</summary>
    public Intent Subject => Candidate ?? Primary!;
}

/// <summary>Aligns two intent sequences with a Myers diff; intents are equal when their normalised forms match.</summary>
public static class IntentAligner
{
    /// <summary>Aligns <paramref name="primary"/> with <paramref name="candidate"/>.</summary>
    public static IReadOnlyList<AlignedIntent> Align(IReadOnlyList<Intent> primary, IReadOnlyList<Intent> candidate)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(candidate);
        var script = Myers.Diff(primary.Select(Shape).ToList(), candidate.Select(Shape).ToList());
        var result = new List<AlignedIntent>(script.Count);
        foreach (var (op, i, j) in script)
        {
            switch (op)
            {
                case Myers.Op.Equal:
                    var changes = CompareValues(primary[i].Values, candidate[j].Values);
                    result.Add(new AlignedIntent(changes.Count == 0 ? AlignOp.Same : AlignOp.Changed, primary[i], candidate[j], changes));
                    break;
                case Myers.Op.Delete:
                    result.Add(new AlignedIntent(AlignOp.Removed, primary[i], null, []));
                    break;
                default:
                    result.Add(new AlignedIntent(AlignOp.Added, null, candidate[j], []));
                    break;
            }
        }

        return result;
    }

    /// <summary>The normalised form intents are compared by.</summary>
    public static string Shape(Intent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return $"{intent.Kind}|{intent.Normalized}";
    }

    /// <summary>Per-field differences between two value lists, in the primary's field order, then the candidate's extra fields.</summary>
    public static IReadOnlyList<FieldChange> CompareValues(IList<TypedValue> primary, IList<TypedValue> candidate)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(candidate);
        var right = new Dictionary<string, TypedValue>(StringComparer.Ordinal);
        foreach (var v in candidate)
        {
            right.TryAdd(v.Name, v);
        }

        var changes = new List<FieldChange>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in primary)
        {
            if (!seen.Add(a.Name))
            {
                continue;
            }

            if (!right.TryGetValue(a.Name, out var b))
            {
                changes.Add(new FieldChange(a.Name, a.Value, null));
            }
            else if (!Values.Same(a.Value, b.Value))
            {
                changes.Add(new FieldChange(a.Name, a.Value, b.Value));
            }
        }

        foreach (var b in candidate.Where(b => seen.Add(b.Name)))
        {
            changes.Add(new FieldChange(b.Name, null, b.Value));
        }

        return changes;
    }
}

/// <summary>Myers' O(ND) shortest edit script over two sequences.</summary>
public static class Myers
{
    /// <summary>Edit operation.</summary>
    public enum Op
    {
        /// <summary>Both sides have the element (indices into both).</summary>
        Equal,

        /// <summary>Only the left side has it (index into left).</summary>
        Delete,

        /// <summary>Only the right side has it (index into right).</summary>
        Insert,
    }

    /// <summary>
    /// Shortest edit script from <paramref name="a"/> to <paramref name="b"/>, in order.
    /// Each step carries the left index (or -1) and the right index (or -1). Deletions come before insertions at the same point.
    /// </summary>
    public static IReadOnlyList<(Op Op, int Left, int Right)> Diff<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var eq = comparer ?? EqualityComparer<T>.Default;
        int n = a.Count, m = b.Count, max = n + m, offset = max + 1;
        var v = new int[(2 * max) + 3];
        var trace = new List<int[]>();
        var done = false;
        for (var d = 0; d <= max && !done; d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]) ? v[offset + k + 1] : v[offset + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && eq.Equals(a[x], b[y]))
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;
                if (x >= n && y >= m)
                {
                    done = true;
                    break;
                }
            }
        }

        var steps = new List<(Op, int, int)>();
        int cx = n, cy = m;
        for (var d = trace.Count - 1; d >= 0 && (cx > 0 || cy > 0); d--)
        {
            var vd = trace[d];
            var k = cx - cy;
            int prevK;
            if (d == 0)
            {
                prevK = k;
            }
            else
            {
                prevK = k == -d || (k != d && vd[offset + k - 1] < vd[offset + k + 1]) ? k + 1 : k - 1;
            }

            var prevX = d == 0 ? 0 : vd[offset + prevK];
            var prevY = prevX - prevK;
            while (cx > prevX && cy > prevY)
            {
                cx--;
                cy--;
                steps.Add((Op.Equal, cx, cy));
            }

            if (d > 0)
            {
                if (cx == prevX)
                {
                    steps.Add((Op.Insert, -1, prevY));
                }
                else
                {
                    steps.Add((Op.Delete, prevX, -1));
                }

                cx = prevX;
                cy = prevY;
            }
        }

        steps.Reverse();
        return steps;
    }
}
