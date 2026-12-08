using Doppelrun.Host;
using Microsoft.EntityFrameworkCore;
using ShopApi;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<ShopDb>((sp, o) => o.UseSqlite(sp.GetRequiredService<IConfiguration>().GetConnectionString("Shop") ?? "Data Source=shop.db"));
builder.Services.AddHttpClient<TaxClient>((sp, c) => c.BaseAddress = new Uri(sp.GetRequiredService<IConfiguration>()["Tax:BaseUrl"] ?? "http://localhost:5099/"));
builder.Services.AddDoppelrun(o =>
{
    o.SampleRate = builder.Configuration.GetValue("Doppelrun:SampleRate", 0.05);
    o.AdminKey = builder.Configuration["Doppelrun:AdminKey"];
});

var app = builder.Build();
Seed.EnsureDatabase(app);
app.UseDoppelrun();
app.MapDoppelrunAdmin();

// v2: product listings name their currency (added to the response, the query is unchanged).
app.MapGet("/products", async (ShopDb db, CancellationToken ct) =>
    (await db.Products.OrderBy(p => p.Id).Select(p => new { p.Id, p.Name, p.Price }).ToListAsync(ct))
        .Select(p => new { p.Id, p.Name, p.Price, currency = "EUR" }));

app.MapGet("/products/{id:int}", async (int id, ShopDb db, CancellationToken ct) =>
    await db.Products.FindAsync([id], ct) is { } p ? Results.Ok(new { p.Id, p.Name, p.Price, p.Stock }) : Results.NotFound());

app.MapPost("/orders", async (OrderRequest request, ShopDb db, TaxClient tax, TimeProvider time, CancellationToken ct) =>
{
    if (request.Quantity <= 0 || await db.Products.FindAsync([request.ProductId], ct) is not { } product)
    {
        return Results.BadRequest();
    }

    var rate = await tax.RateAsync(request.Country, ct);
    // v2: totals round half away from zero instead of to even.
    var total = Math.Round(product.Price * request.Quantity * (1 + rate), 2, MidpointRounding.AwayFromZero);
    var order = new Order
    {
        ProductId = product.Id,
        Quantity = request.Quantity,
        Country = request.Country,
        Total = total,
        CreatedAt = time.GetUtcNow().UtcDateTime,
    };
    db.Orders.Add(order);
    await db.SaveChangesAsync(ct);

    // v2: orders now reserve stock.
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Products SET Stock = Stock - {request.Quantity} WHERE Id = {product.Id}", ct);
    return Results.Created($"/orders/{order.Id}", new { order.Id, order.Total });
});

app.MapGet("/orders/{id:int}", async (int id, ShopDb db, CancellationToken ct) =>
    await db.Orders.FindAsync([id], ct) is { } o
        ? Results.Ok(new { o.Id, o.ProductId, o.Quantity, o.Total, o.CreatedAt, servedAt = DateTime.UtcNow })
        : Results.NotFound());

app.Run();

/// <summary>Entry point type, visible to WebApplicationFactory.</summary>
public partial class Program;
