using System.Globalization;
using System.Text;
using Doppelrun.Core.Normalize;
using FsCheck.Xunit;

namespace Doppelrun.Core.Tests;

public sealed class CanonicalJsonTests
{
    [Property(MaxTest = 400)]
    public bool Key_order_and_whitespace_never_change_the_canonical_form(int seed)
    {
        var tree = RandomTree(new Random(seed), depth: 0);
        var a = Write(tree, new Random(seed ^ 0x5bd1e995), shuffle: true);
        var b = Write(tree, new Random(seed ^ 0x1b873593), shuffle: true);
        var plain = Write(tree, new Random(0), shuffle: false);
        var ca = CanonicalJson.Canonicalize(a);
        return ca == CanonicalJson.Canonicalize(b) && ca == CanonicalJson.Canonicalize(plain);
    }

    [Property(MaxTest = 200)]
    public bool Canonical_form_is_a_fixed_point(int seed)
    {
        var json = Write(RandomTree(new Random(seed), 0), new Random(seed), shuffle: true);
        var once = CanonicalJson.Canonicalize(json);
        return once == CanonicalJson.Canonicalize(once);
    }

    [Theory]
    [InlineData("1", "1.0")]
    [InlineData("20.00", "20")]
    [InlineData("1e2", "100")]
    [InlineData("-0", "0")]
    [InlineData("0.10", "1e-1")]
    public void Numbers_compare_as_decimals(string a, string b)
    {
        Assert.Equal(CanonicalJson.Canonicalize(a), CanonicalJson.Canonicalize(b));
    }

    [Fact]
    public void Different_decimals_stay_different()
    {
        Assert.NotEqual(CanonicalJson.Canonicalize("19.99"), CanonicalJson.Canonicalize("20.00"));
        Assert.Equal("19.99", CanonicalJson.Canonicalize("19.990"));
    }

    [Fact]
    public void Numbers_outside_the_decimal_range_fall_back_to_doubles()
    {
        Assert.Equal("1E+300", CanonicalJson.Canonicalize("1e300"));
    }

    [Fact]
    public void Last_duplicate_key_wins_and_keys_sort_ordinally()
    {
        Assert.Equal("""{"B":1,"a":3}""", CanonicalJson.Canonicalize("""{ "a": 1, "B": 1, "a": 3 }"""));
    }

    [Fact]
    public void Strings_are_unescaped_then_written_consistently()
    {
        Assert.Equal(CanonicalJson.Canonicalize("\"caf\\u00e9\""), CanonicalJson.Canonicalize("\"café\""));
    }

    [Fact]
    public void TryParse_returns_null_for_non_json()
    {
        Assert.Null(CanonicalJson.TryParse(Encoding.UTF8.GetBytes("<html>")));
        Assert.Null(CanonicalJson.TryParse(ReadOnlyMemory<byte>.Empty));
    }

    private abstract record Node;
    private sealed record Leaf(string Json) : Node;
    private sealed record Arr(List<Node> Items) : Node;
    private sealed record Obj(List<(string Key, Node Value)> Props) : Node;

    private static Node RandomTree(Random r, int depth)
    {
        var pick = depth > 3 ? r.Next(4) : r.Next(6);
        return pick switch
        {
            0 => new Leaf(r.Next(3) switch { 0 => "null", 1 => "true", _ => "false" }),
            1 => new Leaf((r.Next(-100000, 100000) / 100m).ToString(CultureInfo.InvariantCulture)),
            2 => new Leaf("\"" + RandomKey(r) + "\""),
            3 => new Leaf(r.Next(1000).ToString(CultureInfo.InvariantCulture)),
            4 => new Arr([.. Enumerable.Range(0, r.Next(4)).Select(_ => RandomTree(r, depth + 1))]),
            _ => new Obj([.. Enumerable.Range(0, r.Next(5)).Select(i => (RandomKey(r) + i, RandomTree(r, depth + 1)))]),
        };
    }

    private static string RandomKey(Random r)
    {
        const string alphabet = "abcXYZ_é 1";
        return new string([.. Enumerable.Range(0, 1 + r.Next(6)).Select(_ => alphabet[r.Next(alphabet.Length)])]);
    }

    private static string Write(Node n, Random r, bool shuffle)
    {
        string Ws() => shuffle ? new string(' ', r.Next(3)) + (r.Next(4) == 0 ? "\n\t" : string.Empty) : string.Empty;
        return n switch
        {
            Leaf l => Ws() + l.Json + Ws(),
            Arr a => Ws() + "[" + string.Join(",", a.Items.Select(i => Write(i, r, shuffle))) + "]" + Ws(),
            Obj o => Ws() + "{" + string.Join(",", (shuffle ? o.Props.OrderBy(_ => r.Next()) : o.Props.AsEnumerable())
                .Select(p => Ws() + "\"" + p.Key + "\"" + Ws() + ":" + Write(p.Value, r, shuffle))) + "}" + Ws(),
            _ => throw new InvalidOperationException(),
        };
    }
}
