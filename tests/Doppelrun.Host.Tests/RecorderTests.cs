using System.Net.Http.Json;
using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Host.Run;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Doppelrun.Host.Tests;

public sealed class RecorderTests
{
    private static HttpRequestMessage Get(string path, int trace = 1)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("traceparent", $"00-{trace:x32}-00f067aa0ba902b7-01");
        return request;
    }

    [Fact]
    public async Task A_sampled_request_records_its_database_reads_and_http_calls()
    {
        await using var app = await TestApp.StartAsync();
        var response = await app.Client.SendAsync(Get("/items/2", 7));
        var clientBody = await response.Content.ReadAsByteArrayAsync();
        var exchange = await app.Sink.NextAsync();

        Assert.Equal(7.ToString("x32"), exchange.Id);
        Assert.Equal("/items/{id:int}", exchange.Endpoint);
        Assert.Equal(clientBody, exchange.Primary.Body.ToArray());
        Assert.Equal(200, exchange.Primary.Status);

        var query = Assert.Single(exchange.Tape.Records, r => r.Key.Kind == IoKind.DbReader);
        Assert.Equal("SELECT", query.Key.Verb);
        var row = Assert.Single(Assert.Single(query.ResultSets).Rows);
        Assert.Contains("item 2", row);
        var http = Assert.Single(exchange.Tape.Records, r => r.Key.Kind == IoKind.Http);
        Assert.Equal("tax.local/rate?country=FR", http.Key.Target);
        Assert.Equal("""{"rate":0.2}""", Encoding.UTF8.GetString(http.ResponseBody.Span));
        Assert.True(query.Sequence < http.Sequence);

        var intent = Assert.Single(exchange.Tape.Intents);
        Assert.Equal(IntentKind.HttpCall, intent.Kind);
        Assert.Equal("GET tax.local/rate?country=FR", intent.Normalized);
    }

    [Fact]
    public async Task The_primary_reads_exactly_the_recorded_rows()
    {
        await using var app = await TestApp.StartAsync();
        var json = await (await app.Client.SendAsync(Get("/items/3"))).Content.ReadAsStringAsync();
        Assert.Contains("\"price\":3.99", json, StringComparison.Ordinal);
        Assert.Contains("\"createdAt\":\"2026-01-03T10:00:00", json, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"item 3\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writes_are_recorded_as_intents_with_their_values()
    {
        await using var app = await TestApp.StartAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/items")
        {
            Content = JsonContent.Create(new { name = "new", price = 12.50m, createdAt = "2026-02-01T00:00:00Z" }),
        };
        var response = await app.Client.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        var exchange = await app.Sink.NextAsync();
        var insert = Assert.Single(exchange.Tape.Intents);
        Assert.Equal("INSERT", insert.Verb);
        Assert.Equal("Items", insert.Target);
        Assert.Contains(insert.Values, v => v.Name == "Price" && v.Value == "12.50");
        Assert.Contains(insert.Values, v => v.Name == "Name" && v.Value == "new");
        Assert.Contains("\"name\":\"new\"", Encoding.UTF8.GetString(exchange.Request.Body.Span), StringComparison.Ordinal);
        Assert.Equal(exchange.Tape.Intents, exchange.Primary.Intents);
    }

    [Fact]
    public async Task Requests_over_the_row_cap_are_dropped_but_served_in_full()
    {
        await using var app = await TestApp.StartAsync(o => o.MaxTapeRows = 50, items: 60);
        var items = await (await app.Client.SendAsync(Get("/items"))).Content.ReadFromJsonAsync<List<Item>>();
        Assert.Equal(60, items!.Count);
        await WaitForAsync(() => app.Services.GetRequiredService<DoppelrunCounters>().IneligibleCount == 1);
        Assert.Empty(app.Sink.Items);
    }

    [Fact]
    public async Task The_response_tee_returns_identical_bytes_to_the_client()
    {
        var payload = new byte[300_000];
        new Random(5).NextBytes(payload);
        await using var app = await TestApp.StartAsync(map: a => a.MapGet("/blob", async (HttpContext ctx) =>
        {
            ctx.Response.ContentType = "application/octet-stream";
            for (var i = 0; i < payload.Length; i += 7_001)
            {
                await ctx.Response.Body.WriteAsync(payload.AsMemory(i, Math.Min(7_001, payload.Length - i)));
            }
        }));
        var received = await (await app.Client.SendAsync(Get("/blob"))).Content.ReadAsByteArrayAsync();
        Assert.Equal(payload, received);
        Assert.Equal(payload, (await app.Sink.NextAsync()).Primary.Body.ToArray());
    }

    [Fact]
    public async Task Bodies_over_the_limit_reach_the_client_but_are_not_mirrored()
    {
        var payload = Encoding.UTF8.GetBytes(new string('x', 5_000));
        await using var app = await TestApp.StartAsync(o => o.MaxBodyBytes = 4_096, a =>
        {
            a.MapGet("/big", () => Results.Bytes(payload, "text/plain"));
            a.MapPost("/echo", async (HttpRequest r) => Results.Text(await new StreamReader(r.Body).ReadToEndAsync()));
        });
        Assert.Equal(payload, await (await app.Client.SendAsync(Get("/big"))).Content.ReadAsByteArrayAsync());
        var echo = await app.Client.PostAsync("/echo", new ByteArrayContent(payload));
        Assert.Equal(payload.Length, (await echo.Content.ReadAsStringAsync()).Length);
        await WaitForAsync(() => app.Services.GetRequiredService<DoppelrunCounters>().IneligibleCount == 2);
        Assert.Empty(app.Sink.Items);
    }

    private sealed class ChunkedContent(byte[] data) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(data).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    [Fact]
    public async Task A_chunked_body_over_the_limit_is_still_read_in_full_by_the_app()
    {
        var payload = Encoding.UTF8.GetBytes(new string('y', 9_000));
        await using var app = await TestApp.StartAsync(o => o.MaxBodyBytes = 4_096, a =>
            a.MapPost("/echo", async (HttpRequest r) => Results.Text((await new StreamReader(r.Body).ReadToEndAsync()).Length.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        var response = await app.Client.PostAsync("/echo", new ChunkedContent(payload));
        Assert.Equal("9000", await response.Content.ReadAsStringAsync());
        await WaitForAsync(() => app.Services.GetRequiredService<DoppelrunCounters>().IneligibleCount == 1);
    }

    [Fact]
    public async Task Unsampled_requests_pass_through_without_a_tape()
    {
        await using var app = await TestApp.StartAsync(o => o.SampleRate = 0);
        var response = await app.Client.SendAsync(Get("/items/1"));
        Assert.True(response.IsSuccessStatusCode);
        await Task.Delay(100);
        Assert.Empty(app.Sink.Items);
        Assert.Equal(1, app.Stub.Calls);
    }

    [Fact]
    public async Task Nothing_is_recorded_while_the_sink_is_not_accepting()
    {
        await using var app = await TestApp.StartAsync();
        app.Sink.IsAccepting = false;
        await app.Client.SendAsync(Get("/items/1"));
        await Task.Delay(100);
        Assert.Empty(app.Sink.Items);
    }

    [Fact]
    public async Task Admin_paths_are_not_eligible_by_default()
    {
        await using var app = await TestApp.StartAsync(map: a => a.MapGet("/_doppelrun/ping", () => "pong"));
        await app.Client.SendAsync(Get("/_doppelrun/ping"));
        await Task.Delay(100);
        Assert.Empty(app.Sink.Items);
    }

    internal static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition(), "condition not reached");
    }
}
