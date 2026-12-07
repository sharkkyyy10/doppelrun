using Microsoft.EntityFrameworkCore;

namespace Fixture.Candidate;

/// <summary>Fixture database.</summary>
public sealed class FixtureDb(DbContextOptions<FixtureDb> options) : DbContext(options)
{
    /// <summary>Products.</summary>
    public DbSet<Product> Products => Set<Product>();
}

/// <summary>A product.</summary>
public sealed class Product
{
    /// <summary>Key.</summary>
    public int Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; } = "";

    /// <summary>Price.</summary>
    public decimal Price { get; set; }
}

/// <summary>An object of the candidate context, rooted on purpose by the leak fixture.</summary>
public sealed class LeakMarker;
