using Microsoft.EntityFrameworkCore;

namespace ShopApi;

/// <summary>The shop database.</summary>
public sealed class ShopDb(DbContextOptions<ShopDb> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();

    public DbSet<Order> Orders => Set<Order>();
}

public sealed class Product
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public decimal Price { get; set; }

    public int Stock { get; set; }
}

public sealed class Order
{
    public int Id { get; set; }

    public int ProductId { get; set; }

    public int Quantity { get; set; }

    public string Country { get; set; } = "";

    public decimal Total { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>Body of <c>POST /orders</c>.</summary>
public sealed record OrderRequest(int ProductId, int Quantity, string Country);

/// <summary>Answer of the tax service.</summary>
public sealed record TaxRate(decimal Rate);

/// <summary>Typed client of the tax service.</summary>
public sealed class TaxClient(HttpClient http)
{
    public async Task<decimal> RateAsync(string country, CancellationToken cancellationToken)
    {
        var rate = await http.GetFromJsonAsync<TaxRate>($"rate?country={Uri.EscapeDataString(country)}", cancellationToken);
        return rate?.Rate ?? throw new InvalidOperationException("the tax service returned no rate");
    }
}

/// <summary>Creates and seeds the database the first time the app starts.</summary>
public static class Seed
{
    public static void EnsureDatabase(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
        var file = db.Database.GetDbConnection().DataSource;
        if (!string.IsNullOrEmpty(file) && File.Exists(file))
        {
            return;
        }

        db.Database.EnsureCreated();
        db.Products.AddRange(
            new Product { Name = "Kettle", Price = 24.99m, Stock = 40 },
            new Product { Name = "Mug", Price = 7.50m, Stock = 200 },
            new Product { Name = "Teapot", Price = 31.00m, Stock = 25 },
            new Product { Name = "Spoon", Price = 2.50m, Stock = 500 },
            new Product { Name = "Cup", Price = 4.10m, Stock = 300 });
        db.SaveChanges();
    }
}
