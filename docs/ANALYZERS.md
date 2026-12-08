# Doppelrun Analyzers

This document describes the Roslyn diagnostics (`DR001`–`DR004`) shipped in `Doppelrun.Analyzers`.

## DR001

**Do not directly construct `HttpClient`** (Severity: `Warning`)

Candidate isolation cannot intercept a directly constructed `HttpClient`; use `IHttpClientFactory`.

### Example

```csharp
public class WeatherClient
{
    public HttpClient Create() => new HttpClient();
}
```

### Fix

Inject `IHttpClientFactory` (or a typed client) through dependency injection:

```csharp
public class WeatherClient
{
    private readonly IHttpClientFactory _factory;

    public WeatherClient(IHttpClientFactory factory)
    {
        _factory = factory;
    }

    public HttpClient Create() => _factory.CreateClient("weather");
}
```

## DR002

**Do not call `DbConnection.Open` or `OpenAsync` directly** (Severity: `Warning`)

Direct calls to `System.Data.Common.DbConnection.Open` or `OpenAsync` (including overrides on derived types such as `SqliteConnection`) bypass framework connection lifecycle interception.

### Example

```csharp
public async Task QueryAsync(SqliteConnection connection, CancellationToken ct)
{
    await connection.OpenAsync(ct);
}
```

### Fix

Let the framework, ORM, or data-access abstraction manage opening and closing the connection (for example, through EF Core `DbContext` or an injected connection provider):

```csharp
public Task<List<Item>> QueryAsync(AppDbContext db, CancellationToken ct)
{
    return db.Items.ToListAsync(ct);
}
```

## DR003

**Avoid non-deterministic time or `Guid` generation inside request handlers** (Severity: `Info`)

Using `DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.Now`, `DateTimeOffset.UtcNow`, or `Guid.NewGuid()` inside a request handler introduces diff noise during replay. Prefer `TimeProvider` or an injected generator.

This rule applies inside:

- Minimal-API handler lambdas passed to `MapGet`, `MapPost`, `MapPut`, `MapDelete`, `MapPatch`, `MapMethods`, or `Map`
- Public methods of classes deriving from `Microsoft.AspNetCore.Mvc.ControllerBase`
- Middleware `Invoke` or `InvokeAsync` methods taking an `HttpContext` parameter

### Example

```csharp
app.MapGet("/timestamp", () => DateTime.UtcNow);
```

### Fix

Inject `TimeProvider` (the DR003 code fix can apply this automatically for `DateTime.UtcNow` and `DateTimeOffset.UtcNow` in minimal-API lambdas) or an injected ID generator:

```csharp
app.MapGet("/timestamp", (TimeProvider time) => time.GetUtcNow().UtcDateTime);
```

## DR004

**Avoid static mutable fields in application assemblies** (Severity: `Info`)

A `static` field that is neither `readonly` nor `const` in an executable (`ConsoleApplication` or `WindowsApplication`) assembly persists state across exchanges and cannot be replayed.

### Example

```csharp
public static class RequestMetrics
{
    public static int TotalRequests;
}
```

### Fix

Move mutable state into a DI-registered service, make the field `static readonly` or `const` if it is immutable, or isolate per-request state inside scoped services:

```csharp
public sealed class RequestMetrics
{
    private int _totalRequests;

    public void Increment() => Interlocked.Increment(ref _totalRequests);
}
```
