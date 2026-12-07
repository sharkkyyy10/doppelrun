using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Core.Diff;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Tests;

public sealed class JsonDiffTests
{
    private static IReadOnlyList<JsonDifference> Diff(string a, string b, bool unordered = false) =>
        JsonDiff.Compare(CanonicalJson.Parse(a), CanonicalJson.Parse(b), unordered);

    [Fact]
    public void Equal_documents_have_no_differences()
    {
        Assert.Empty(Diff("""{"a":[1,2],"b":{"c":1.0}}""", """{ "b": { "c": 1 }, "a": [1, 2] }"""));
    }

    [Fact]
    public void Changed_added_and_removed_are_reported_with_paths()
    {
        var d = Diff("""{"total":19.99,"items":[{"id":1}],"gone":true}""", """{"total":20.00,"items":[{"id":1,"currency":"EUR"}]}""");
        Assert.Equal(
        [
            new JsonDifference("$.gone", ChangeKind.Removed, "true", null),
            new JsonDifference("$.items[0].currency", ChangeKind.Added, null, "\"EUR\""),
            new JsonDifference("$.total", ChangeKind.Changed, "19.99", "20"),
        ], d);
        Assert.Equal("$.items[*].currency", d[1].Pattern);
    }

    [Fact]
    public void Ordered_arrays_compare_by_index()
    {
        var d = Diff("[1,2,3]", "[1,3]");
        Assert.Equal(["$[1] changed", "$[2] removed"], d.Select(x => $"{x.Path} {x.Kind.ToString().ToLowerInvariant()}"));
    }

    [Fact]
    public void Unordered_arrays_compare_as_multisets()
    {
        Assert.Empty(Diff("[1,2,2,3]", "[3,2,1,2]", unordered: true));
        var d = Diff("[1,2]", "[2,4]", unordered: true);
        Assert.Equal(["$[0] removed", "$[1] added"], d.Select(x => $"{x.Path} {x.Kind.ToString().ToLowerInvariant()}"));
    }

    [Fact]
    public void Odd_keys_are_bracket_quoted()
    {
        Assert.Equal("$['a b']", Diff("""{"a b":1}""", """{"a b":2}""")[0].Path);
    }

    [Fact]
    public void Type_changes_are_reported_as_changed()
    {
        Assert.Equal(ChangeKind.Changed, Assert.Single(Diff("""{"a":{"b":1}}""", """{"a":[1]}""")).Kind);
    }

    [Fact]
    public void Response_diff_covers_status_allow_listed_headers_and_body()
    {
        var primary = new WireResponse
        {
            Status = 200,
            Headers = [new Header("Content-Type", "application/json"), new Header("Date", "x")],
            Body = Encoding.UTF8.GetBytes("""{"a":1}"""),
        };
        var candidate = new WireResponse
        {
            Status = 201,
            Headers = [new Header("Content-Type", "application/json; charset=utf-8"), new Header("Date", "y")],
            Body = Encoding.UTF8.GetBytes("""{"a":2}"""),
        };
        var d = ResponseDiff.Compare(primary, candidate);
        Assert.Equal(["status status changed", "header content-type changed", "body $.a changed"], d.Select(x => x.Signature));
    }

    [Fact]
    public void Non_json_bodies_compare_as_bytes()
    {
        var a = new WireResponse { Status = 200, Body = Encoding.UTF8.GetBytes("<p>1</p>") };
        var b = new WireResponse { Status = 200, Body = Encoding.UTF8.GetBytes("<p>2</p>") };
        Assert.Equal("body $ changed", Assert.Single(ResponseDiff.Compare(a, b)).Signature);
        Assert.Empty(ResponseDiff.Compare(a, a));
    }
}
