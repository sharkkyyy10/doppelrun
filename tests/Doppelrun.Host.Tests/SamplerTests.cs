using Doppelrun.Host.Record;

namespace Doppelrun.Host.Tests;

public sealed class SamplerTests
{
    private static string Id(int i) => i.ToString("x32");

    [Fact]
    public void The_same_trace_id_always_gets_the_same_decision()
    {
        for (var i = 0; i < 500; i++)
        {
            Assert.Equal(Sampler.ShouldSample(Id(i), 0.3, 7), Sampler.ShouldSample(Id(i), 0.3, 7));
        }
    }

    [Fact]
    public void Rates_zero_and_one_are_exact()
    {
        Assert.DoesNotContain(Enumerable.Range(0, 1000), i => Sampler.ShouldSample(Id(i), 0));
        Assert.All(Enumerable.Range(0, 1000), i => Assert.True(Sampler.ShouldSample(Id(i), 1)));
    }

    [Fact]
    public void The_sampled_share_follows_the_rate()
    {
        var hits = Enumerable.Range(0, 20_000).Count(i => Sampler.ShouldSample(Id(i), 0.05, 42));
        Assert.InRange(hits, 800, 1200);
    }

    [Fact]
    public void The_seed_changes_which_requests_are_sampled()
    {
        var a = Enumerable.Range(0, 2000).Where(i => Sampler.ShouldSample(Id(i), 0.5, 1)).ToHashSet();
        var b = Enumerable.Range(0, 2000).Where(i => Sampler.ShouldSample(Id(i), 0.5, 2)).ToHashSet();
        Assert.NotEqual(a, b);
    }
}
