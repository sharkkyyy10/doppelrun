using Microsoft.AspNetCore.Http;

namespace Doppelrun.Host;

/// <summary>What happens when the IL safety scan finds I/O that bypasses dependency injection.</summary>
public enum ScanPolicy
{
    /// <summary>Refuse to load the candidate (default).</summary>
    Strict,

    /// <summary>Load anyway and label every result "isolation not guaranteed".</summary>
    Report,
}

/// <summary>Configuration of Doppelrun in the primary app.</summary>
public sealed class DoppelrunOptions
{
    /// <summary>Share of eligible requests mirrored into the candidate, between 0 and 1.</summary>
    public double SampleRate { get; set; } = 0.05;

    /// <summary>Seed of the sampling hash. The same seed and trace id always give the same decision.</summary>
    public ulong SamplingSeed { get; set; }

    /// <summary>Candidate executions allowed at once.</summary>
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>Capacity of the bounded hand-off queue; the oldest exchange is dropped when it is full.</summary>
    public int QueueCapacity { get; set; } = 256;

    /// <summary>Time allowed for one candidate execution.</summary>
    public TimeSpan ExchangeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Time allowed for a candidate's host to start.</summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Decides whether a request may be mirrored at all.</summary>
    public Func<HttpContext, bool> Eligible { get; set; } = ctx => !ctx.Request.Path.StartsWithSegments("/_doppelrun");

    /// <summary>HMAC key for the admin endpoints. Admin endpoints are disabled when it is null or empty.</summary>
    public string? AdminKey { get; set; }

    /// <summary>Directory where uploaded candidates are unpacked.</summary>
    public string CandidateRoot { get; set; } = Path.Combine(AppContext.BaseDirectory, ".doppelrun");

    /// <summary>Largest request or response body recorded, in bytes; bigger requests are not mirrored.</summary>
    public int MaxBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Most database rows recorded for one request; above it the request is not mirrored.</summary>
    public int MaxTapeRows { get; set; } = 10_000;

    /// <summary>Managed heap growth above the startup baseline, in MiB, at which mirroring pauses.</summary>
    public int MemoryBudgetMb { get; set; } = 256;

    /// <summary>Also replay every exchange into the primary's own build, to learn which fields are noise.</summary>
    public bool ControlTwin { get; set; } = true;

    /// <summary>Publish output of the primary's own build, loaded as the control twin. Defaults to the app's base directory.</summary>
    public string ControlTwinPath { get; set; } = AppContext.BaseDirectory;

    /// <summary>What to do when the IL scan finds I/O that bypasses dependency injection.</summary>
    public ScanPolicy ScanPolicy { get; set; } = ScanPolicy.Strict;

    /// <summary>Assemblies (simple names, or prefixes ending in <c>*</c>) the IL scan does not report.</summary>
    public IList<string> ScanAllowList { get; } = [];

    /// <summary>Configuration values given to every candidate and control host (for example a connection string).</summary>
    public IDictionary<string, string?> CandidateConfiguration { get; } = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Endpoints (route patterns) whose JSON arrays are compared ignoring order.</summary>
    public ISet<string> UnorderedArrayEndpoints { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Assemblies loaded once in the default context and shared with candidates, besides the shared framework.
    /// ADO.NET drivers with native bindings belong here: isolated copies keep a collectible context alive.
    /// </summary>
    public IList<string> SharedAssemblies { get; } = ["Microsoft.Data.Sqlite", "SQLitePCLRaw.*"];
}
