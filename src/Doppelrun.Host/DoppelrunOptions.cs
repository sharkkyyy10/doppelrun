using Microsoft.AspNetCore.Http;

namespace Doppelrun.Host;

/// <summary>Configuration of Doppelrun in the primary app.</summary>
public sealed class DoppelrunOptions
{
    /// <summary>Share of eligible requests mirrored into the candidate, between 0 and 1.</summary>
    public double SampleRate { get; set; } = 0.05;

    /// <summary>Candidate executions allowed at once.</summary>
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>Capacity of the bounded hand-off queue; the oldest exchange is dropped when it is full.</summary>
    public int QueueCapacity { get; set; } = 256;

    /// <summary>Time allowed for one candidate execution.</summary>
    public TimeSpan ExchangeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Decides whether a request may be mirrored at all.</summary>
    public Func<HttpContext, bool> Eligible { get; set; } = ctx => !ctx.Request.Path.StartsWithSegments("/_doppelrun");

    /// <summary>HMAC key for the admin endpoints. Admin endpoints are disabled when it is null or empty.</summary>
    public string? AdminKey { get; set; }

    /// <summary>Directory where uploaded candidates are unpacked.</summary>
    public string CandidateRoot { get; set; } = Path.Combine(AppContext.BaseDirectory, ".doppelrun");
}
