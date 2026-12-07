using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Core.Diff;
using Doppelrun.Core.Match;

namespace Doppelrun.Core.Tests;

public sealed class MatcherTests
{
    private static IoRecord Http(int seq, string url, string body = "", int status = 200) => new()
    {
        Key = IoKeys.Http("POST", new Uri(url), Encoding.UTF8.GetBytes(body)),
        RawText = url,
        Sequence = seq,
        RequestBody = Encoding.UTF8.GetBytes(body),
        Status = status,
    };

    [Fact]
    public void Exact_matches_are_consumed_in_order_of_occurrence()
    {
        var m = new IoMatcher([Http(0, "http://tax/rate?c=FR", status: 201), Http(1, "http://tax/rate?c=FR", status: 202)]);
        var key = IoKeys.Http("POST", new Uri("http://TAX/rate?c=FR"), []);
        Assert.Equal(201, m.Match(key).Record!.Status);
        Assert.Equal(202, m.Match(key).Record!.Status);
        Assert.Equal(MatchKind.Unrecorded, m.Match(key).Kind);
    }

    [Fact]
    public void Same_shape_with_a_different_body_names_the_differing_fields()
    {
        var m = new IoMatcher([Http(0, "http://tax/calc", """{"amount":19.99,"country":"FR"}""")]);
        var body = Encoding.UTF8.GetBytes("""{"country":"FR","amount":20.00}""");
        var result = m.Match(IoKeys.Http("POST", new Uri("http://tax/calc"), body), body: body);
        Assert.Equal(MatchKind.BodyMismatch, result.Kind);
        Assert.Equal(new FieldChange("$.amount", "19.99", "20"), Assert.Single(result.Fields));
    }

    [Fact]
    public void Database_mismatches_name_parameters()
    {
        TypedValue[] recorded = [new("@p0", "Int32", "1")];
        TypedValue[] asked = [new("@p0", "Int32", "2")];
        var record = new IoRecord { Key = IoKeys.Db(IoKind.DbReader, "SELECT * FROM t WHERE id = @p0", recorded), RawText = "", Parameters = recorded };
        var result = new IoMatcher([record]).Match(IoKeys.Db(IoKind.DbReader, "select * from t where id = @p0", asked), asked);
        Assert.Equal(MatchKind.BodyMismatch, result.Kind);
        Assert.Equal(new FieldChange("@p0", "1", "2"), Assert.Single(result.Fields));
    }

    [Fact]
    public void Calls_never_made_are_reported_as_skipped()
    {
        var m = new IoMatcher([Http(0, "http://a/"), Http(1, "http://b/")]);
        m.Match(IoKeys.Http("POST", new Uri("http://b/"), []));
        Assert.Equal("http://a/", Assert.Single(m.Skipped()).RawText);
    }

    [Fact]
    public void Noise_is_masked_only_after_three_observations()
    {
        var noise = new NoiseModel();
        noise.Observe("/orders/{id}", ["body $.servedAt", "body $.servedAt"]);
        noise.Observe("/orders/{id}", ["body $.servedAt"]);
        Assert.False(noise.IsNoisy("/orders/{id}", "body $.servedAt"));
        noise.Observe("/orders/{id}", ["body $.servedAt"]);
        Assert.True(noise.IsNoisy("/orders/{id}", "body $.servedAt"));
        Assert.False(noise.IsNoisy("/products", "body $.servedAt"));
        Assert.Equal(new NoiseMask("/orders/{id}", "body $.servedAt", 3), Assert.Single(noise.Masks()));
    }
}
