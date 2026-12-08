using System.Reflection;
using System.Runtime.Loader;
using Doppelrun.Host;
using Fixture.Candidate;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<FixtureDb>((sp, o) => o.UseSqlite(sp.GetRequiredService<IConfiguration>().GetConnectionString("Fixture") ?? "Data Source=fixture.db"));
builder.Services.AddHttpClient("tax", c => c.BaseAddress = new Uri("http://tax.local/"));
builder.Services.AddDoppelrun(o => o.SampleRate = 1);
var app = builder.Build();
if (app.Configuration["Fixture:FailStartup"] == "leak")
{
    // Leaks, then fails to start: the loader must notice the leak and refuse further loads.
    AppContext.SetData("doppelrun.fixture.failed-leak", new LeakMarker());
    throw new InvalidOperationException("fixture startup failure");
}

if (app.Configuration["Fixture:Leak"] == "true")
{
    // Roots a candidate object in a static of the shared framework: the context can never be collected.
    AppContext.SetData("doppelrun.fixture.leak", new LeakMarker());
}

app.UseDoppelrun();
app.MapDoppelrunAdmin();
app.MapGet("/info", (TimeProvider time) => new
{
    efCore = typeof(DbContext).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
    context = AssemblyLoadContext.GetLoadContext(typeof(DbContext).Assembly)?.Name,
    now = time.GetUtcNow(),
});
app.MapGet("/products", async (FixtureDb db) => await db.Products.OrderBy(p => p.Id).ToListAsync());
app.MapGet("/tax", async (IHttpClientFactory http) => await http.CreateClient("tax").GetStringAsync("rate?country=FR"));
app.MapPost("/products", async (Product product, FixtureDb db) =>
{
    db.Products.Add(product);
    await db.SaveChangesAsync();
    return Results.Created($"/products/{product.Id}", product);
});
app.Run();

/// <summary>Entry point type, visible to WebApplicationFactory.</summary>
public partial class Program;
