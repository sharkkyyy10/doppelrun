using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Doppelrun.Core;
using Doppelrun.Core.Admin;
using Doppelrun.Core.Report;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Doppelrun.Host.Tests;

[Collection(CandidateGroup.Name)]
public sealed class AdminTests(CandidateFixtures fixtures)
{
    private const string Key = "admin-test-key";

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
        request.Headers.Add(AdminSignature.SignatureHeader, AdminSignature.Sign(Key, method.Method, path, Hashing.Sha256Hex(body), ts));
        return request;
    }

    private static byte[] ZipOf(string directory, string label, string? extraDll = null)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                zip.CreateEntryFromFile(file, Path.GetRelativePath(directory, file).Replace('\\', '/'));
            }

            if (extraDll is not null)
            {
                zip.CreateEntryFromFile(extraDll, Path.GetFileName(extraDll));
            }

            using var manifest = zip.CreateEntry("doppelrun.json").Open();
            manifest.Write(Encoding.UTF8.GetBytes($$"""{"entry":"Fixture.Candidate.dll","label":"{{label}}"}"""));
        }

        return stream.ToArray();
    }

    private WebApplicationFactory<Program> Primary(Action<DoppelrunOptions>? configure = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "doppelrun-admin-" + Guid.NewGuid().ToString("N")[..8]);
        return new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Fixture", "Data Source=" + Path.Combine(root, "p.db"));
            b.ConfigureTestServices(s =>
            {
                s.Configure<DoppelrunOptions>(o =>
                {
                    o.AdminKey = Key;
                    o.CandidateRoot = root;
                    o.ControlTwin = false;
                    configure?.Invoke(o);
                });
            });
        });
    }

    [Fact]
    public async Task Admin_endpoints_push_report_and_unload_a_candidate_with_a_real_signature()
    {
        await using var primary = Primary();
        var client = primary.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/_doppelrun/status")).StatusCode);

        var push = await client.SendAsync(Signed(HttpMethod.Put, "/_doppelrun/candidate", ZipOf(fixtures.CandidatePublish, "v2")));
        var pushed = await push.Content.ReadAsStringAsync();
        Assert.True(push.StatusCode == HttpStatusCode.OK, pushed);
        using (var status = JsonDocument.Parse(pushed))
        {
            Assert.Equal("loaded", status.RootElement.GetProperty("state").GetString());
            Assert.Equal("v2", status.RootElement.GetProperty("label").GetString());
            Assert.Equal(64, status.RootElement.GetProperty("sha").GetString()!.Length);
        }

        var report = await (await client.SendAsync(Signed(HttpMethod.Get, "/_doppelrun/report"))).Content.ReadAsStringAsync();
        Assert.Empty(ReportValidator.Validate(report));

        var replay = Signed(HttpMethod.Get, "/_doppelrun/status");
        var again = new HttpRequestMessage(HttpMethod.Get, "/_doppelrun/status");
        foreach (var h in replay.Headers)
        {
            again.Headers.Add(h.Key, h.Value);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(replay)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(again)).StatusCode);

        var delete = await client.SendAsync(Signed(HttpMethod.Delete, "/_doppelrun/candidate"));
        using var deleted = JsonDocument.Parse(await delete.Content.ReadAsStringAsync());
        Assert.True(deleted.RootElement.GetProperty("unload").GetProperty("unloaded").GetBoolean());
        Assert.Equal("none", deleted.RootElement.GetProperty("status").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Pushing_the_running_zip_again_or_a_refused_build_leaves_the_live_candidate_intact()
    {
        await using var primary = Primary();
        var client = primary.CreateClient();
        var zip = ZipOf(fixtures.CandidatePublish, "live");
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Signed(HttpMethod.Put, "/_doppelrun/candidate", zip))).StatusCode);
        await Task.Delay(1100); // an identical body in the same second is, correctly, refused as a replay
        var again = await client.SendAsync(Signed(HttpMethod.Put, "/_doppelrun/candidate", zip));
        Assert.True(again.StatusCode == HttpStatusCode.OK, await again.Content.ReadAsStringAsync());

        var unsafeDll = Path.Combine(CandidateFixtures.RepoRoot(), "tests/Fixtures/Fixture.Unsafe/bin/Release/net10.0/Fixture.Unsafe.dll");
        var refused = await client.SendAsync(Signed(HttpMethod.Put, "/_doppelrun/candidate", ZipOf(fixtures.CandidatePublish, "bad", unsafeDll)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        using var status = JsonDocument.Parse(await (await client.SendAsync(Signed(HttpMethod.Get, "/_doppelrun/status"))).Content.ReadAsStringAsync());
        Assert.Equal("loaded", status.RootElement.GetProperty("state").GetString());
        Assert.Equal("live", status.RootElement.GetProperty("label").GetString());
        Assert.Contains("pushed: bad", status.RootElement.GetProperty("load_error").GetString(), StringComparison.Ordinal);
        await client.SendAsync(Signed(HttpMethod.Delete, "/_doppelrun/candidate"));
    }

    [Fact]
    public async Task The_strict_policy_refuses_a_candidate_with_unsafe_io()
    {
        await using var primary = Primary();
        var unsafeDll = Path.Combine(CandidateFixtures.RepoRoot(), "tests/Fixtures/Fixture.Unsafe/bin/Release/net10.0/Fixture.Unsafe.dll");
        var response = await primary.CreateClient().SendAsync(Signed(HttpMethod.Put, "/_doppelrun/candidate", ZipOf(fixtures.CandidatePublish, "bad", unsafeDll)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unsafe", body.RootElement.GetProperty("error").GetString());
        Assert.Contains(body.RootElement.GetProperty("scan").EnumerateArray(), f => f.GetString()!.Contains("HttpClient::.ctor", StringComparison.Ordinal));
        Assert.Equal("load_failed", body.RootElement.GetProperty("status").GetProperty("state").GetString());
    }

    [Fact]
    public async Task Unsigned_or_oversized_requests_are_refused_before_their_body_is_used()
    {
        await using var primary = Primary();
        var client = primary.CreateClient();
        var unsigned = new HttpRequestMessage(HttpMethod.Put, "/_doppelrun/candidate") { Content = new ByteArrayContent(new byte[2 * 1024 * 1024]) };
        var refused = await client.SendAsync(unsigned);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("missing signature", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var stale = new HttpRequestMessage(HttpMethod.Get, "/_doppelrun/status");
        stale.Headers.Add(AdminSignature.TimestampHeader, "1000");
        stale.Headers.Add(AdminSignature.SignatureHeader, "sha256=" + new string('0', 64));
        Assert.Contains("stale timestamp", await (await client.SendAsync(stale)).Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var big = Signed(HttpMethod.Get, "/_doppelrun/status", new byte[(1024 * 1024) + 1]);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await client.SendAsync(big)).StatusCode);
    }

    [Fact]
    public async Task Admin_endpoints_are_not_mapped_without_a_key()
    {
        await using var primary = Primary(o => o.AdminKey = null);
        Assert.Equal(HttpStatusCode.NotFound, (await primary.CreateClient().SendAsync(Signed(HttpMethod.Get, "/_doppelrun/status"))).StatusCode);
    }
}
