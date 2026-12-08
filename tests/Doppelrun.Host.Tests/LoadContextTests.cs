using System.Net.Http.Json;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Doppelrun.Contracts;
using Doppelrun.Core.Normalize;
using Doppelrun.Host.Candidate;

namespace Doppelrun.Host.Tests;

[Collection(CandidateGroup.Name)]
public sealed class LoadContextTests(CandidateFixtures fixtures)
{
    private static WireRequest Request(string method, string path, string? json = null) => new()
    {
        ExchangeId = "t",
        Method = method,
        PathAndQuery = path,
        Headers = json is null ? [] : [new Header("Content-Type", "application/json")],
        Body = json is null ? ReadOnlyMemory<byte>.Empty : Encoding.UTF8.GetBytes(json),
    };

    private static Tape EmptyTape(DateTimeOffset at) => new() { StartedAt = at };

    private async Task<LoadedCandidate> LoadAsync(Action<DoppelrunOptions>? configure = null, string label = "test") =>
        await CandidateFixtures.Loader(configure).LoadAsync(fixtures.Copy(fixtures.CandidatePublish), "Fixture.Candidate.dll", label, null, CancellationToken.None);

    [Fact]
    public async Task The_candidate_runs_its_own_ef_core_copy_in_its_own_context()
    {
        var loaded = await LoadAsync(label: "isolation");
        var at = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);
        var response = await loaded.Instance!.HandleAsync(Request("GET", "/info"), EmptyTape(at), CancellationToken.None);
        Assert.Null(response.Error);
        using var info = JsonDocument.Parse(response.Body);
        var hostEf = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;
        Assert.StartsWith("10.0.15", hostEf, StringComparison.Ordinal);
        Assert.StartsWith("10.0.14", info.RootElement.GetProperty("efCore").GetString(), StringComparison.Ordinal);
        Assert.Equal("doppelrun:isolation", info.RootElement.GetProperty("context").GetString());
        Assert.Equal(at, info.RootElement.GetProperty("now").GetDateTimeOffset());

        Assert.DoesNotContain(AssemblyLoadContext.Default.Assemblies, a => !a.IsDynamic && a.Location.StartsWith(loaded.Directory, StringComparison.Ordinal));
        Assert.DoesNotContain(AssemblyLoadContext.Default.Assemblies, a => a.GetName().Name == "Doppelrun.Twin");
        Assert.True((await loaded.UnloadAsync()).Unloaded);
    }

    [Fact]
    public async Task Reads_are_answered_from_the_primary_recording_without_opening_a_database()
    {
        var exchange = await fixtures.RecordAsync(new HttpRequestMessage(HttpMethod.Get, "/products"));
        var loaded = await LoadAsync();
        var response = await loaded.Instance!.HandleAsync(exchange.Request, exchange.Tape, CancellationToken.None);
        Assert.Null(response.Error);
        Assert.Equal(200, response.Status);
        Assert.Equal(CanonicalJson.Parse(exchange.Primary.Body).ToString(), CanonicalJson.Parse(response.Body).ToString());
        Assert.Empty(response.Divergences);
        Assert.Empty(response.Intents);
        Assert.Empty(Directory.GetFiles(loaded.Directory, "*.db"));
        Assert.True((await loaded.UnloadAsync()).Unloaded);
    }

    [Fact]
    public async Task Outgoing_http_is_replayed_and_unrecorded_calls_never_reach_the_network()
    {
        var exchange = await fixtures.RecordAsync(new HttpRequestMessage(HttpMethod.Get, "/tax"));
        var calls = fixtures.Tax.Calls;
        var loaded = await LoadAsync();
        var replayed = await loaded.Instance!.HandleAsync(exchange.Request, exchange.Tape, CancellationToken.None);
        Assert.Equal("""{"rate":0.2}""", Encoding.UTF8.GetString(replayed.Body.Span));
        Assert.Empty(replayed.Divergences);
        Assert.Equal("GET tax.local/rate?country=FR", Assert.Single(replayed.Intents).Normalized);

        var unrecorded = await loaded.Instance!.HandleAsync(Request("GET", "/tax"), EmptyTape(DateTimeOffset.UnixEpoch), CancellationToken.None);
        // The 599 answer makes GetStringAsync throw inside the candidate; an unhandled candidate exception is an error.
        Assert.Equal(0, unrecorded.Status);
        Assert.StartsWith("System.Net.Http.HttpRequestException", unrecorded.Error, StringComparison.Ordinal);
        var divergence = Assert.Single(unrecorded.Divergences);
        Assert.Equal("unrecorded", divergence.Kind);
        Assert.Equal("Http GET tax.local/rate?country=FR", divergence.Call);
        Assert.Equal(calls, fixtures.Tax.Calls);
        Assert.True((await loaded.UnloadAsync()).Unloaded);
    }

    [Fact]
    public async Task Writes_are_suppressed_and_reported_as_intents()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/products") { Content = JsonContent.Create(new { name = "teapot", price = 31.00m }) };
        var exchange = await fixtures.RecordAsync(request);
        var primaryInsert = Assert.Single(exchange.Tape.Intents);
        var loaded = await LoadAsync();
        var response = await loaded.Instance!.HandleAsync(exchange.Request, exchange.Tape, CancellationToken.None);
        Assert.Null(response.Error);
        Assert.Equal(201, response.Status);
        var insert = Assert.Single(response.Intents);
        Assert.Equal(primaryInsert.Normalized, insert.Normalized);
        Assert.Equal(primaryInsert.Values, insert.Values);
        Assert.Equal(CanonicalJson.Parse(exchange.Primary.Body).ToString(), CanonicalJson.Parse(response.Body).ToString());

        var products = await fixtures.Primary.GetFromJsonAsync<List<JsonElement>>("/products");
        Assert.Single(products!, p => p.GetProperty("name").GetString() == "teapot");
        Assert.True((await loaded.UnloadAsync()).Unloaded);
    }

    [Fact]
    public async Task A_replay_header_sent_by_a_client_cannot_detach_the_candidate_from_its_tape()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/products");
        request.Headers.Add("X-Doppelrun-Replay", "spoofed");
        var exchange = await fixtures.RecordAsync(request);
        Assert.Contains(exchange.Request.Headers, h => h.Name == "X-Doppelrun-Replay");
        var loaded = await LoadAsync();
        var response = await loaded.Instance!.HandleAsync(exchange.Request, exchange.Tape, CancellationToken.None);
        Assert.Empty(response.Divergences);
        Assert.Equal(CanonicalJson.Parse(exchange.Primary.Body).ToString(), CanonicalJson.Parse(response.Body).ToString());
        Assert.True((await loaded.UnloadAsync()).Unloaded);
    }

    [Fact]
    public async Task An_app_without_a_host_fails_to_load_with_no_host()
    {
        var e = await Assert.ThrowsAsync<CandidateLoadException>(() =>
            CandidateFixtures.Loader().LoadAsync(fixtures.Copy(fixtures.NoHostPublish), "Fixture.NoHost.dll", "nohost", null, CancellationToken.None));
        Assert.Equal("no_host", e.Reason);
    }

    [Fact]
    public async Task A_directory_that_is_not_a_publish_output_is_refused()
    {
        var dir = fixtures.Copy(fixtures.CandidatePublish);
        File.Delete(Path.Combine(dir, "Fixture.Candidate.runtimeconfig.json"));
        var e = await Assert.ThrowsAsync<CandidateLoadException>(() =>
            CandidateFixtures.Loader().LoadAsync(dir, "Fixture.Candidate.dll", "x", null, CancellationToken.None));
        Assert.Equal("not_publish_output", e.Reason);
    }

    [Fact]
    public async Task Unloading_a_clean_candidate_is_verified()
    {
        var loaded = await LoadAsync();
        await loaded.Instance!.HandleAsync(Request("GET", "/info"), EmptyTape(DateTimeOffset.UnixEpoch), CancellationToken.None);
        var result = await loaded.UnloadAsync();
        Assert.True(result.Unloaded);
        Assert.False(result.Leak);
        Assert.InRange(result.Passes, 1, UnloadVerifier.MaxPasses);
    }

    [Fact]
    public async Task A_candidate_that_leaks_and_then_fails_to_start_blocks_further_loads()
    {
        var e = await Assert.ThrowsAsync<CandidateLoadException>(() =>
            LoadAsync(o => o.CandidateConfiguration["Fixture:FailStartup"] = "leak", label: "failing"));
        Assert.Equal("blocked_by_leak", e.Reason);
        Assert.Contains("fixture startup failure", e.Message, StringComparison.Ordinal);
        Assert.Contains("Fixture.Candidate.LeakMarker", e.Message, StringComparison.Ordinal);
        AppContext.SetData("doppelrun.fixture.failed-leak", null);
    }

    [Fact]
    public async Task A_candidate_rooted_in_a_shared_static_is_reported_as_a_leak()
    {
        var loaded = await LoadAsync(o => o.CandidateConfiguration["Fixture:Leak"] = "true", label: "leaky");
        var result = await loaded.UnloadAsync();
        Assert.True(result.Leak);
        Assert.False(result.Unloaded);
        Assert.Contains("Fixture.Candidate.LeakMarker", result.RootedTypes);
        AppContext.SetData("doppelrun.fixture.leak", null);
    }
}
