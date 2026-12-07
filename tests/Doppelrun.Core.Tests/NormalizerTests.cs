using Doppelrun.Contracts;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Tests;

public sealed class NormalizerTests
{
    [Theory]
    [InlineData("http://Tax.Local/rate?country=FR&b=2&a=1", "tax.local/rate?a=1&b=2&country=FR")]
    [InlineData("https://api.example.com:443/x?z", "api.example.com/x?z")]
    [InlineData("http://h:8080/", "h:8080/")]
    [InlineData("/relative?b=1&a=2#frag", "/relative?a=2&b=1")]
    public void Urls_normalise_host_path_and_sorted_query(string url, string expected)
    {
        Assert.Equal(expected, UrlNormalizer.Normalize(url));
    }

    [Fact]
    public void Only_allow_listed_headers_take_part_lower_cased_and_sorted()
    {
        var headers = HeaderNormalizer.ForDiff(
        [
            new Header("Date", "Mon"),
            new Header("Content-Type", "application/json"),
            new Header("Vary", "Accept"),
            new Header("vary", "Origin"),
        ]);
        Assert.Equal(["content-type=application/json", "vary=Accept, Origin"], headers.Select(h => $"{h.Key}={h.Value}"));
    }

    [Theory]
    [InlineData("20", "20.00", true)]
    [InlineData("19.99", "20.00", false)]
    [InlineData("abc", "abc", true)]
    [InlineData(null, "0", false)]
    [InlineData(null, null, true)]
    public void Values_compare_numerically_when_both_are_numbers(string? a, string? b, bool same)
    {
        Assert.Equal(same, Values.Same(a, b));
    }

    [Fact]
    public void Typed_values_use_invariant_formats()
    {
        Assert.Equal(new TypedValue("x", "Decimal", "20.00"), Values.Typed("x", 20.00m));
        Assert.Equal(new TypedValue("x", null, null), Values.Typed("x", DBNull.Value));
        Assert.Equal("2026-01-02T03:04:05.0000000Z", Values.Format(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        Assert.Equal("0.1", Values.Format(0.1d));
    }
}
