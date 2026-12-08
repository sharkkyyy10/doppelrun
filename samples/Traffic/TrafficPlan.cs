using System.Globalization;

namespace Traffic;

/// <summary>One request of a traffic plan.</summary>
/// <param name="Index">Position in the plan, from zero.</param>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">Path and query.</param>
/// <param name="Json">JSON body, or <c>null</c>.</param>
/// <param name="TraceId">W3C trace id (32 hex digits), unique per request.</param>
public sealed record TrafficRequest(int Index, string Method, string Path, string? Json, string TraceId)
{
    /// <summary>The <c>traceparent</c> header value.</summary>
    public string TraceParent => $"00-{TraceId}-00f067aa0ba902b7-01";
}

/// <summary>A seeded mix of ShopApi requests: product listings and lookups, orders, and order lookups.</summary>
public static class TrafficPlan
{
    private static readonly string[] Countries = ["FR", "DE", "NL", "LU"];

    /// <summary>Creates <paramref name="count"/> requests; the same seed always yields the same plan.</summary>
    public static IReadOnlyList<TrafficRequest> Create(int count = 300, int seed = 20261208)
    {
        var random = new Random(seed);
        var plan = new List<TrafficRequest>(count);
        var orders = 0;
        for (var i = 0; i < count; i++)
        {
            var trace = seed.ToString("x8", CultureInfo.InvariantCulture) + (i + 1).ToString("x24", CultureInfo.InvariantCulture);
            var roll = random.Next(100);
            if (roll < 25)
            {
                plan.Add(new TrafficRequest(i, "GET", "/products", null, trace));
            }
            else if (roll < 45)
            {
                plan.Add(new TrafficRequest(i, "GET", $"/products/{random.Next(1, 7)}", null, trace));
            }
            else if (roll < 80 || orders == 0)
            {
                var json = $$"""{"productId":{{random.Next(1, 6)}},"quantity":{{random.Next(1, 4)}},"country":"{{Countries[random.Next(Countries.Length)]}}"}""";
                plan.Add(new TrafficRequest(i, "POST", "/orders", json, trace));
                orders++;
            }
            else
            {
                plan.Add(new TrafficRequest(i, "GET", $"/orders/{random.Next(1, orders + 1)}", null, trace));
            }
        }

        return plan;
    }

    /// <summary>Tax rates answered by the test tax service.</summary>
    public static decimal RateFor(string country) => country switch
    {
        "FR" => 0.20m,
        "DE" => 0.19m,
        "NL" => 0.21m,
        "LU" => 0.17m,
        _ => 0m,
    };
}
