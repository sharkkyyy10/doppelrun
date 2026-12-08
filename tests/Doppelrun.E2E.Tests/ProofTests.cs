using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Doppelrun.Core;
using Doppelrun.Core.Admin;
using Doppelrun.Core.Report;
using Doppelrun.Host;
using Doppelrun.Host.Run;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Traffic;
using Xunit.Abstractions;

namespace Doppelrun.E2E.Tests;

/// <summary>
/// The end-to-end proof: ShopApi v1 serves real traffic with Doppelrun, v2 is pushed through the signed admin endpoint,
/// and the report must contain exactly v2's deliberate changes while v2 never touches the network or the database.
/// </summary>
public sealed class ProofTests(ITestOutputHelper output)
{
    private const string AdminKey = "e2e-admin-key";
    private const string Header = "X-E2E-Baseline";

    [Fact]
    public async Task V2_rehearses_inside_v1_and_the_report_shows_exactly_its_changes()
    {
        var root = Path.Combine(Path.GetTempPath(), "doppelrun-e2e-" + Guid.NewGuid().ToString("N")[..8]);
        var v1 = Path.Combine(root, "v1");
        var v2 = Path.Combine(root, "v2");
        await Task.WhenAll(Repo.PublishAsync("samples/ShopApi.V1/ShopApi.V1.csproj", v1), Repo.PublishAsync("samples/ShopApi.V2/ShopApi.V2.csproj", v2));
        await using var tax = await TaxService.StartAsync();
        var database = Path.Combine(root, "shop.db");

        await using var primary = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Shop", "Data Source=" + database);
            b.UseSetting("Tax:BaseUrl", tax.BaseUrl);
            b.ConfigureTestServices(s => s.Configure<DoppelrunOptions>(o =>
            {
                o.SampleRate = 1;
                o.AdminKey = AdminKey;
                o.ControlTwin = true;
                o.ControlTwinPath = v1;
                o.CandidateRoot = Path.Combine(root, "candidates");
                o.QueueCapacity = 1024;
                o.MaxConcurrency = 2;
                o.ExchangeTimeout = TimeSpan.FromSeconds(30);
                o.Eligible = ctx => !ctx.Request.Path.StartsWithSegments("/_doppelrun") && !ctx.Request.Headers.ContainsKey(Header);
                o.CandidateConfiguration["ConnectionStrings:Shop"] = "Data Source=" + database;
                o.CandidateConfiguration["Tax:BaseUrl"] = tax.BaseUrl;
            }));
        });
        var client = primary.CreateClient();
        var plan = TrafficPlan.Create();

        // Warm the primary up on reads only (no state change), outside mirroring.
        foreach (var path in new[] { "/products", "/products/1", "/orders/1" })
        {
            for (var i = 0; i < 10; i++)
            {
                using var warm = new HttpRequestMessage(HttpMethod.Get, path);
                warm.Headers.Add(Header, "1");
                await client.SendAsync(warm);
            }
        }

        // Push v2 through the admin endpoint with a real signature.
        var push = await client.SendAsync(Signed(HttpMethod.Put, "/_doppelrun/candidate", ZipOf(v2, "v2.0.0-rc1")));
        var pushBody = await push.Content.ReadAsStringAsync();
        Assert.True(push.IsSuccessStatusCode, pushBody);
        using (var pushed = JsonDocument.Parse(pushBody))
        {
            Assert.Equal("loaded", pushed.RootElement.GetProperty("state").GetString());
            Assert.Equal("loaded", pushed.RootElement.GetProperty("control").GetString());
            Assert.DoesNotContain(pushed.RootElement.GetProperty("scan").EnumerateArray(), f => f.GetString()!.StartsWith("io", StringComparison.Ordinal));
        }

        // Mirrored pass: 300 deterministic requests; every outgoing HTTP request in the process is recorded.
        using var outgoing = new OutgoingHttp();
        var taxBefore = tax.Calls;
        outgoing.Recording = true;
        // Paired design: every request is sent mirrored, then at once again with mirroring off, so both arms see the same
        // machine state (garbage collections, background replays, other processes) and the difference is what
        // Doppelrun adds to the request path.
        var (mirrored, baseline) = await SendPairedAsync(client, plan);
        var scheduler = primary.Services.GetRequiredService<Scheduler>();
        await scheduler.WaitForIdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(3));
        outgoing.Recording = false;
        var orderPosts = plan.Count(r => r.Method == "POST");
        var primaryPosts = 2 * orderPosts;
        var taxCalls = tax.Calls - taxBefore;

        output.WriteLine("status after the mirrored pass: " + await (await client.SendAsync(Signed(HttpMethod.Get, "/_doppelrun/status"))).Content.ReadAsStringAsync());
        var reportResponse = await client.SendAsync(Signed(HttpMethod.Get, "/_doppelrun/report"));
        var reportJson = await reportResponse.Content.ReadAsStringAsync();
        Assert.Empty(ReportValidator.Validate(reportJson));
        var report = ReportJson.Deserialize(reportJson);
        output.WriteLine($"stats: candidate p50 {report.Stats.CandidateP50Ms} ms, p95 {report.Stats.CandidateP95Ms} ms, primary p50 {report.Stats.PrimaryP50Ms} ms");

        // 1. No socket was opened by the candidate or the control twin: every outgoing request went to the tax
        //    service, one per order the primary served (mirrored and baseline), and the tax service saw exactly those.
        Assert.Equal(primaryPosts, taxCalls);
        Assert.Equal(primaryPosts, outgoing.Requests.Count);
        Assert.All(outgoing.Requests, u => Assert.StartsWith(tax.BaseUrl + "rate?country=", u.ToString(), StringComparison.Ordinal));

        // 2. Every exchange was compared, none failed.
        Assert.Equal(plan.Count, report.Exchanges);
        Assert.Equal(0, report.Stats.CandidateErrors);

        // 3. Exactly the deliberate changes, and nothing else, are reported as regressions.
        var real = report.Findings.Where(f => !f.Noisy).Select(f => $"{f.Endpoint} {f.Signature}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
        [
            "/orders body $.total changed",
            "/orders intent INSERT Orders Total changed",
            "/orders intent UPDATE Products added",
            "/products body $[*].currency added",
        ], real);

        // 3a. The rounding change shows up as exact one-cent differences.
        var rounding = report.Findings.Single(f => f.Signature == "intent INSERT Orders Total changed");
        Assert.All(rounding.Examples.SelectMany(e => e.Changes), c =>
            Assert.Equal(0.01m, Math.Abs(decimal.Parse(c.Candidate!, CultureInfo.InvariantCulture) - decimal.Parse(c.Primary!, CultureInfo.InvariantCulture))));
        var update = report.Findings.Single(f => f.Signature == "intent UPDATE Products added");
        Assert.Equal(orderPosts, update.Count);
        Assert.Contains(update.Examples[0].Changes, c => c.Field == "Stock" && c.Candidate!.StartsWith("Stock - ", StringComparison.Ordinal));

        // 3b. The time stamp v1 and v2 both serve is masked by the control twin, not reported.
        Assert.Contains(report.Noise, m => m is { Endpoint: "/orders/{id:int}", Path: "body $.servedAt" });
        Assert.All(report.Findings.Where(f => f.Signature.Contains("servedAt", StringComparison.Ordinal)), f => Assert.True(f.Noisy));

        // 3c. Unchanged endpoints have no findings.
        Assert.DoesNotContain(report.Findings, f => !f.Noisy && f.Endpoint is "/products/{id:int}" or "/orders/{id:int}");

        // 4. Added latency for sampled requests, measured robustly: five rounds of 200 paired read-only requests with
        //    mirroring live (candidate and control replays running in the background, as in production). Each round
        //    gives an added p99; the median of the rounds is asserted, so one burst of machine noise cannot decide it.
        var rounds = new List<(double AddedP50, double AddedP99)>();
        for (var round = 0; round < 5; round++)
        {
            var m = new List<double>();
            var b = new List<double>();
            for (var i = 0; i < 200; i++)
            {
                var path = i % 2 == 0 ? "/products" : $"/products/{(i % 5) + 1}";
                var trace = $"1a7e{round:x4}{i + 1:x24}";
                var r = new TrafficRequest(i, "GET", path, null, trace);
                m.Add(await TimeAsync(client, r, baseline: false));
                b.Add(await TimeAsync(client, r, baseline: true));
            }

            rounds.Add((Repo.Percentile(m, 0.50) - Repo.Percentile(b, 0.50), Repo.Percentile(m, 0.99) - Repo.Percentile(b, 0.99)));
        }

        var added99 = rounds.Select(r => r.AddedP99).Order().ElementAt(2);
        var added50 = rounds.Select(r => r.AddedP50).Order().ElementAt(2);

        // 5. Unloading v2 is verified.
        var delete = await client.SendAsync(Signed(HttpMethod.Delete, "/_doppelrun/candidate"));
        using var deleted = JsonDocument.Parse(await delete.Content.ReadAsStringAsync());
        var unload = deleted.RootElement.GetProperty("unload");
        Assert.True(unload.GetProperty("unloaded").GetBoolean());

        output.WriteLine($"primary latency over the run, mirrored: p50 {Repo.Ms(Repo.Percentile(mirrored, 0.5))} ms, p99 {Repo.Ms(Repo.Percentile(mirrored, 0.99))} ms");
        output.WriteLine($"primary latency over the run, baseline: p50 {Repo.Ms(Repo.Percentile(baseline, 0.5))} ms, p99 {Repo.Ms(Repo.Percentile(baseline, 0.99))} ms");
        output.WriteLine($"added latency per round (p99): {string.Join(", ", rounds.Select(r => Repo.Ms(r.AddedP99)))} ms");
        output.WriteLine($"added latency: p50 {Repo.Ms(added50)} ms, p99 {Repo.Ms(added99)} ms (median of 5 rounds); unload passes {unload.GetProperty("passes").GetInt32()}");
        if (Environment.GetEnvironmentVariable("CI") == "true")
        {
            Assert.True(added99 <= 25, $"added p99 latency {Repo.Ms(added99)} ms exceeds 25 ms");
        }

        // 6. The demo report is reproducible.
        var demo = Path.Combine(Repo.Root(), "site/public/demo/report.json");
        if (Environment.GetEnvironmentVariable("DOPPELRUN_WRITE_DEMO") == "1")
        {
            await File.WriteAllTextAsync(demo, reportJson);
            await File.WriteAllTextAsync(Path.Combine(Repo.Root(), "docs/results/e2e.json"), Results(report, mirrored, baseline, rounds, unload.GetProperty("passes").GetInt32(), orderPosts));
        }

        Assert.Equal(ReportJson.MaskVolatile(await File.ReadAllTextAsync(demo)), ReportJson.MaskVolatile(reportJson));
    }

    private static async Task<(List<double> Mirrored, List<double> Baseline)> SendPairedAsync(HttpClient client, IReadOnlyList<TrafficRequest> plan)
    {
        var mirrored = new List<double>(plan.Count);
        var baseline = new List<double>(plan.Count);
        foreach (var r in plan)
        {
            mirrored.Add(await TimeAsync(client, r, baseline: false));
            baseline.Add(await TimeAsync(client, r, baseline: true));
        }

        return (mirrored, baseline);
    }

    private static async Task<double> TimeAsync(HttpClient client, TrafficRequest r, bool baseline)
    {
        using var request = new HttpRequestMessage(new HttpMethod(r.Method), r.Path);
        request.Headers.Add("traceparent", r.TraceParent);
        if (baseline)
        {
            request.Headers.Add(Header, "1");
        }

        if (r.Json is not null)
        {
            request.Content = new StringContent(r.Json, Encoding.UTF8, "application/json");
        }

        var clock = Stopwatch.StartNew();
        using var response = await client.SendAsync(request);
        await response.Content.ReadAsByteArrayAsync();
        return clock.Elapsed.TotalMilliseconds;
    }

    private static HttpRequestMessage Signed(HttpMethod method, string path, byte[]? body = null)
    {
        body ??= [];
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var request = new HttpRequestMessage(method, path);
        if (body.Length > 0)
        {
            request.Content = new ByteArrayContent(body);
        }

        request.Headers.Add(AdminSignature.TimestampHeader, ts.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(AdminSignature.SignatureHeader, AdminSignature.Sign(AdminKey, method.Method, path, Hashing.Sha256Hex(body), ts));
        return request;
    }

    private static byte[] ZipOf(string directory, string label)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            // Sorted entries with a fixed time stamp: the same build always gives the same archive, and so the same sha.
            var stamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(Path.GetRelativePath(directory, file).Replace('\\', '/'));
                entry.LastWriteTime = stamp;
                using var target = entry.Open();
                using var source = File.OpenRead(file);
                source.CopyTo(target);
            }

            var manifestEntry = zip.CreateEntry("doppelrun.json");
            manifestEntry.LastWriteTime = stamp;
            using var manifest = manifestEntry.Open();
            manifest.Write(Encoding.UTF8.GetBytes($$"""{"entry":"ShopApi.dll","label":"{{label}}"}"""));
        }

        return stream.ToArray();
    }

    private static string Results(Contracts.Report report, List<double> mirrored, List<double> baseline, List<(double AddedP50, double AddedP99)> rounds, int unloadPasses, int orders)
    {
        var node = new JsonObject
        {
            ["source"] = "tests/Doppelrun.E2E.Tests/ProofTests.cs (DOPPELRUN_WRITE_DEMO=1)",
            ["latency_method"] = "paired: each request sent mirrored, then immediately again with mirroring off, in one process; added latency is the median over 5 rounds of 200 paired read requests",
            ["requests"] = mirrored.Count,
            ["orders"] = orders,
            ["exchanges_compared"] = report.Exchanges,
            ["candidate_errors"] = report.Stats.CandidateErrors,
            ["regression_findings"] = report.Findings.Count(f => !f.Noisy),
            ["noisy_findings"] = report.Findings.Count(f => f.Noisy),
            ["noise_masks"] = report.Noise.Count,
            ["primary_ms"] = new JsonObject
            {
                ["mirrored_p50"] = Math.Round(Repo.Percentile(mirrored, 0.5), 3),
                ["mirrored_p99"] = Math.Round(Repo.Percentile(mirrored, 0.99), 3),
                ["baseline_p50"] = Math.Round(Repo.Percentile(baseline, 0.5), 3),
                ["baseline_p99"] = Math.Round(Repo.Percentile(baseline, 0.99), 3),
            },
            ["added_ms"] = new JsonObject
            {
                ["p50_median_of_rounds"] = Math.Round(rounds.Select(r => r.AddedP50).Order().ElementAt(2), 3),
                ["p99_median_of_rounds"] = Math.Round(rounds.Select(r => r.AddedP99).Order().ElementAt(2), 3),
                ["p99_per_round"] = new JsonArray([.. rounds.Select(r => (JsonNode)Math.Round(r.AddedP99, 3))]),
            },
            ["candidate_ms"] = new JsonObject { ["p50"] = report.Stats.CandidateP50Ms, ["p95"] = report.Stats.CandidateP95Ms },
            ["unload_passes"] = unloadPasses,
            ["machine"] = $"{Environment.ProcessorCount} cores, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}",
        };
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}
