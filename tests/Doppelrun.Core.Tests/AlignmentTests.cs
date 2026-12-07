using Doppelrun.Contracts;
using Doppelrun.Core.Diff;
using FsCheck.Xunit;

namespace Doppelrun.Core.Tests;

public sealed class AlignmentTests
{
    private static string Script(string a, string b) => string.Concat(Myers.Diff(a.ToList(), b.ToList()).Select(s => s.Op switch
    {
        Myers.Op.Equal => "=" + a[s.Left],
        Myers.Op.Delete => "-" + a[s.Left],
        _ => "+" + b[s.Right],
    }));

    [Theory]
    [InlineData("", "", "")]
    [InlineData("abc", "abc", "=a=b=c")]
    [InlineData("abc", "", "-a-b-c")]
    [InlineData("", "xy", "+x+y")]
    [InlineData("abc", "abxc", "=a=b+x=c")]
    [InlineData("abcabba", "cbabac", "-a-b=c+b=a=b-b=a+c")]
    public void Myers_matches_hand_made_scripts(string a, string b, string expected)
    {
        Assert.Equal(expected, Script(a, b));
    }

    [Property(MaxTest = 300)]
    public bool Myers_script_rebuilds_both_sides_with_minimal_edits(int seed)
    {
        var r = new Random(seed);
        var a = Enumerable.Range(0, r.Next(12)).Select(_ => r.Next(4)).ToList();
        var b = Enumerable.Range(0, r.Next(12)).Select(_ => r.Next(4)).ToList();
        var script = Myers.Diff(a, b);
        var left = script.Where(s => s.Op != Myers.Op.Insert).Select(s => a[s.Left]).ToList();
        var right = script.Where(s => s.Op != Myers.Op.Delete).Select(s => b[s.Right]).ToList();
        var equalsHold = script.Where(s => s.Op == Myers.Op.Equal).All(s => a[s.Left] == b[s.Right]);
        var edits = script.Count(s => s.Op != Myers.Op.Equal);
        return left.SequenceEqual(a) && right.SequenceEqual(b) && equalsHold && edits == a.Count + b.Count - (2 * Lcs(a, b));
    }

    private static int Lcs(List<int> a, List<int> b)
    {
        var t = new int[a.Count + 1, b.Count + 1];
        for (var i = 1; i <= a.Count; i++)
        {
            for (var j = 1; j <= b.Count; j++)
            {
                t[i, j] = a[i - 1] == b[j - 1] ? t[i - 1, j - 1] + 1 : Math.Max(t[i - 1, j], t[i, j - 1]);
            }
        }

        return t[a.Count, b.Count];
    }

    private static Intent Write(string sql, params (string Field, string Value)[] values) => new()
    {
        Kind = IntentKind.DbWrite,
        Verb = sql.Split(' ')[0],
        Target = sql.Split(' ')[1],
        Normalized = sql,
        Values = [.. values.Select(v => new TypedValue(v.Field, "Decimal", v.Value))],
    };

    [Fact]
    public void Same_shape_with_changed_values_reports_per_column_changes()
    {
        var aligned = IntentAligner.Align(
            [Write("INSERT Orders (Total) VALUES (?)", ("Total", "19.99")), Write("INSERT Audit (x) VALUES (?)", ("x", "1"))],
            [Write("INSERT Orders (Total) VALUES (?)", ("Total", "20.00")), Write("UPDATE Products SET Stock = ?", ("Stock", "Stock - 2")),
             Write("INSERT Audit (x) VALUES (?)", ("x", "1.0"))]);
        Assert.Equal([AlignOp.Changed, AlignOp.Added, AlignOp.Same], aligned.Select(a => a.Op));
        Assert.Equal(new FieldChange("Total", "19.99", "20.00"), Assert.Single(aligned[0].Changes));
        Assert.Equal("UPDATE", aligned[1].Subject.Verb);
    }

    [Fact]
    public void Missing_writes_are_removed()
    {
        var aligned = IntentAligner.Align([Write("DELETE Carts WHERE Id = ?", ("where:Id", "1"))], []);
        Assert.Equal(AlignOp.Removed, Assert.Single(aligned).Op);
    }

    [Fact]
    public void Value_comparison_names_added_and_dropped_fields()
    {
        var changes = IntentAligner.CompareValues(
            [new TypedValue("a", "Int32", "1"), new TypedValue("b", "Int32", "2")],
            [new TypedValue("a", "Int32", "1"), new TypedValue("c", "Int32", "3")]);
        Assert.Equal([new FieldChange("b", "2", null), new FieldChange("c", null, "3")], changes);
    }
}
