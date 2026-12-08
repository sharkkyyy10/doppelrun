using Doppelrun.Contracts;
using Doppelrun.Host.Run;
using Fixture.Candidate;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Doppelrun.Host.Tests;

[Collection(CandidateGroup.Name)]
public sealed class RuntimeTests(CandidateFixtures fixtures)
{
    [Fact]
    public async Task The_control_twin_masks_noise_and_swapping_candidates_unloads_the_old_one()
    {
        var database = Path.Combine(Path.GetTempPath(), "doppelrun-runtime-" + Guid.NewGuid().ToString("N")[..8] + ".db");
        var control = fixtures.Copy(fixtures.CandidatePublish);
        await using var primary = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Fixture", "Data Source=" + database);
            b.ConfigureTestServices(s => s.Configure<DoppelrunOptions>(o =>
            {
                o.SampleRate = 1;
                o.ControlTwinPath = control;
            }));
        });
        var client = primary.CreateClient();
        using (var scope = primary.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FixtureDb>();
            await db.Database.EnsureCreatedAsync();
            db.Products.Add(new Product { Name = "kettle", Price = 24.99m });
            await db.SaveChangesAsync();
        }

        var runtime = primary.Services.GetRequiredService<DoppelrunRuntime>();
        var scheduler = primary.Services.GetRequiredService<Scheduler>();
        await runtime.PushAsync(fixtures.Copy(fixtures.CandidatePublish), "Fixture.Candidate.dll", new CandidateInfo { Label = "v2" }, CancellationToken.None);
        Assert.Equal(LoadState.Loaded, runtime.State);
        Assert.Equal("loaded", runtime.ControlState);

        for (var i = 1; i <= 4; i++)
        {
            await Send(client, "/info", i);
            await Send(client, "/products", 100 + i);
        }

        await scheduler.WaitForIdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
        var report = runtime.BuildReport(null, null);
        Assert.Equal(8, report.Exchanges);
        Assert.Contains(report.Noise, m => m is { Endpoint: "/info", Path: "body $.now" });
        Assert.All(report.Findings.Where(f => f.Endpoint == "/info"), f => Assert.True(f.Noisy, f.Signature));
        Assert.DoesNotContain(report.Findings, f => f.Endpoint == "/products");

        await runtime.PushAsync(fixtures.Copy(fixtures.CandidatePublish), "Fixture.Candidate.dll", new CandidateInfo { Label = "v3" }, CancellationToken.None);
        Assert.True(runtime.LastUnload!.Unloaded);
        Assert.Equal(0, runtime.BuildReport(null, null).Exchanges);

        var unload = await runtime.UnloadAsync(CancellationToken.None);
        Assert.True(unload!.Unloaded);
        Assert.Equal(LoadState.None, runtime.State);
        Assert.False(scheduler.IsAccepting);
    }

    private static async Task Send(HttpClient client, string path, int trace)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("traceparent", $"00-{trace:x32}-00f067aa0ba902b7-01");
        (await client.SendAsync(request)).EnsureSuccessStatusCode();
    }
}
