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
        var mirrored = await SendAllAsync(client, plan, baseline: false);
        var scheduler = primary.Services.GetRequiredService<Scheduler>();
        await scheduler.WaitForIdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(3));
        outgoing.Recording = false;
        var orderPosts = plan.Count(r => r.Method == "POST");
        var taxCalls = tax.Calls - taxBefore;

        output.WriteLine("status after the mirrored pass: " + await (await client.SendAsync(Signed(HttpMethod.Get, "/_doppelrun/status"))).Content.ReadAsStringAsync());
        var reportResponse = await client.SendAsync(Signed(HttpMethod.Get, "/_doppelrun/report"));
        var reportJson = await reportResponse.Content.ReadAsStringAsync();
        Assert.Empty(ReportValidator.Validate(reportJson));
        var report = ReportJson.Deserialize(reportJson);
        output.WriteLine($"stats: candidate p50 {report.Stats.CandidateP50Ms} ms, p95 {report.Stats.CandidateP95Ms} ms, primary p50 {report.Stats.PrimaryP50Ms} ms");

        // Baseline pass: the same requests, not eligible for mirroring, to measure what Doppelrun adds.
        var baseline = await SendAllAsync(client, plan, baseline: true);

        // 1. No socket was opened by the candidate or the control twin: every outgoing request went to the tax
        //    service, one per order the primary served, and the tax service saw exactly those.
        Assert.Equal(orderPosts, taxCalls);
        Assert.Equal(orderPosts, outgoing.Requests.Count);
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

        // 4. Unloading v2 is verified.
        var delete = await client.SendAsync(Signed(HttpMethod.Delete, "/_doppelrun/candidate"));
        using var deleted = JsonDocument.Parse(await delete.Content.ReadAsStringAsync());
        var unload = deleted.RootElement.GetProperty("unload");
        Assert.True(unload.GetProperty("unloaded").GetBoolean());

        // 5. Added latency for sampled requests.
        var added99 = Repo.Percentile(mirrored, 0.99) - Repo.Percentile(baseline, 0.99);
        var added50 = Repo.Percentile(mirrored, 0.50) - Repo.Percentile(baseline, 0.50);
        output.WriteLine($"primary latency, mirrored: p50 {Repo.Ms(Repo.Percentile(mirrored, 0.5))} ms, p99 {Repo.Ms(Repo.Percentile(mirrored, 0.99))} ms");
        output.WriteLine($"primary latency, baseline: p50 {Repo.Ms(Repo.Percentile(baseline, 0.5))} ms, p99 {Repo.Ms(Repo.Percentile(baseline, 0.99))} ms");
        output.WriteLine($"added latency: p50 {Repo.Ms(added50)} ms, p99 {Repo.Ms(added99)} ms; unload passes {unload.GetProperty("passes").GetInt32()}");
        if (Environment.GetEnvironmentVariable("CI") == "true")
        {
            Assert.True(added99 <= 25, $"added p99 latency {Repo.Ms(added99)} ms exceeds 25 ms");
        }

        // 6. The demo report is reproducible.
        var demo = Path.Combine(Repo.Root(), "site/public/demo/report.json");
        if (Environment.GetEnvironmentVariable("DOPPELRUN_WRITE_DEMO") == "1")
        {
            await File.WriteAllTextAsync(demo, reportJson);
            await File.WriteAllTextAsync(Path.Combine(Repo.Root(), "docs/results/e2e.json"), Results(report, mirrored, baseline, unload.GetProperty("passes").GetInt32(), orderPosts));
        }

        Assert.Equal(ReportJson.MaskVolatile(await File.ReadAllTextAsync(demo)), ReportJson.MaskVolatile(reportJson));
    }

    private static async Task<List<double>> SendAllAsync(HttpClient client, IReadOnlyList<TrafficRequest> plan, bool baseline)
    {
        var times = new List<double>(plan.Count);
        foreach (var r in plan)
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
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        return times;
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

    private static string Results(Contracts.Report report, List<double> mirrored, List<double> baseline, int unloadPasses, int orders)
    {
        var node = new JsonObject
        {
            ["source"] = "tests/Doppelrun.E2E.Tests/ProofTests.cs (DOPPELRUN_WRITE_DEMO=1)",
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
                ["added_p50"] = Math.Round(Repo.Percentile(mirrored, 0.5) - Repo.Percentile(baseline, 0.5), 3),
                ["added_p99"] = Math.Round(Repo.Percentile(mirrored, 0.99) - Repo.Percentile(baseline, 0.99), 3),
            },
            ["candidate_ms"] = new JsonObject { ["p50"] = report.Stats.CandidateP50Ms, ["p95"] = report.Stats.CandidateP95Ms },
            ["unload_passes"] = unloadPasses,
            ["machine"] = $"{Environment.ProcessorCount} cores, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}",
        };
        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }
}
