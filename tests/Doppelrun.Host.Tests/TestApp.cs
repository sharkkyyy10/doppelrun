using System.Collections.Concurrent;
using Doppelrun.Contracts;
using Doppelrun.Host.Run;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Doppelrun.Host.Tests;

public sealed class Item
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public decimal Price { get; set; }

    public DateTime CreatedAt { get; set; }
}

public sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public DbSet<Item> Items => Set<Item>();
}

/// <summary>Collects exchanges handed over by the middleware.</summary>
internal sealed class CapturingSink : IExchangeSink, IDisposable
{
    private readonly ConcurrentQueue<Exchange> _items = new();
    private readonly SemaphoreSlim _signal = new(0);

    public bool IsAccepting { get; set; } = true;

    public IReadOnlyCollection<Exchange> Items => _items;

    public void Enqueue(Exchange exchange)
    {
        _items.Enqueue(exchange);
        _signal.Release();
    }

    public void Dispose() => _signal.Dispose();

    public async Task<Exchange> NextAsync()
    {
        Assert.True(await _signal.WaitAsync(TimeSpan.FromSeconds(10)), "no exchange was handed over");
        return _items.Last();
    }
}

/// <summary>Answers outgoing HTTP calls of the test app without a network.</summary>
internal sealed class StubHandler : HttpMessageHandler
{
    public int Calls;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("""{"rate":0.2}""", System.Text.Encoding.UTF8, "application/json"),
        });
    }
}

/// <summary>A small app hosted in memory with Doppelrun recording into a <see cref="CapturingSink"/>.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly SqliteConnection _keepAlive;

    private TestApp(WebApplication app, SqliteConnection keepAlive, CapturingSink sink, StubHandler stub)
    {
        _app = app;
        _keepAlive = keepAlive;
        Sink = sink;
        Stub = stub;
        Client = app.GetTestClient();
    }

    public HttpClient Client { get; }

    public CapturingSink Sink { get; }

    public StubHandler Stub { get; }

    public IServiceProvider Services => _app.Services;

    public static async Task<TestApp> StartAsync(Action<DoppelrunOptions>? configure = null, Action<WebApplication>? map = null, int items = 3, Action<IServiceCollection>? services = null, bool captureSink = true)
    {
        var name = "file:" + Guid.NewGuid().ToString("N") + "?mode=memory&cache=shared";
        var keepAlive = new SqliteConnection("Data Source=" + name);
        await keepAlive.OpenAsync();
        var sink = new CapturingSink();
        var stub = new StubHandler();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<ShopDb>(o => o.UseSqlite("Data Source=" + name));
        builder.Services.AddHttpClient("tax", c => c.BaseAddress = new Uri("http://tax.local/")).ConfigurePrimaryHttpMessageHandler(() => stub);
        if (captureSink)
        {
            builder.Services.AddSingleton<IExchangeSink>(sink);
        }

        services?.Invoke(builder.Services);
        builder.Services.AddDoppelrun(o =>
        {
            o.SampleRate = 1;
            configure?.Invoke(o);
        });
        var app = builder.Build();
        app.UseDoppelrun();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            await db.Database.EnsureCreatedAsync();
            for (var i = 1; i <= items; i++)
            {
                db.Items.Add(new Item { Name = "item " + i, Price = i + 0.99m, CreatedAt = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddDays(i - 1) });
            }

            await db.SaveChangesAsync();
        }

        app.MapGet("/items/{id:int}", async (int id, ShopDb db, IHttpClientFactory http) =>
        {
            var item = await db.Items.SingleAsync(i => i.Id == id);
            var tax = await http.CreateClient("tax").GetStringAsync("rate?country=FR");
            return Results.Ok(new { item.Id, item.Name, item.Price, item.CreatedAt, tax });
        });
        app.MapGet("/items", async (ShopDb db) => await db.Items.OrderBy(i => i.Id).ToListAsync());
        app.MapPost("/items", async (Item item, ShopDb db) =>
        {
            db.Items.Add(item);
            await db.SaveChangesAsync();
            return Results.Created($"/items/{item.Id}", item);
        });
        map?.Invoke(app);
        await app.StartAsync();
        return new TestApp(app, keepAlive, sink, stub);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        await _keepAlive.DisposeAsync();
        Sink.Dispose();
    }
}
