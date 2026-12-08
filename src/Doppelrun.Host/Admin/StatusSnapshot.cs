using Doppelrun.Host.Candidate;
using Doppelrun.Host.Run;

namespace Doppelrun.Host.Admin;

/// <summary>Body of <c>GET /_doppelrun/status</c> (serialised in snake_case).</summary>
public sealed record StatusSnapshot(
    string State,
    string? Label,
    string? Sha,
    string? LoadError,
    string ScanPolicy,
    IReadOnlyList<string> Scan,
    bool IsolationNotGuaranteed,
    string Control,
    UnloadResult? LastUnload,
    double SampleRate,
    int QueueDepth,
    int QueueCapacity,
    string Breaker,
    DateTimeOffset? BreakerOpenUntil,
    long HeapGrowthMb,
    int MemoryBudgetMb,
    StatusCounts Counts);

/// <summary>Counters in the status.</summary>
public sealed record StatusCounts(long Recorded, long Ineligible, long Dropped, long Completed, long Failed, long Skipped, int ReportExchanges);

internal static class Status
{
    public static StatusSnapshot Snapshot(DoppelrunRuntime runtime, Scheduler scheduler, CircuitBreaker breaker, Budget budget, DoppelrunCounters counters, DoppelrunOptions options) => new(
        State: runtime.State switch
        {
            LoadState.LoadFailed => "load_failed",
            var s => s.ToString().ToLowerInvariant(),
        },
        Label: runtime.Info?.Label,
        Sha: runtime.Info?.Sha,
        LoadError: runtime.LoadError,
        ScanPolicy: options.ScanPolicy.ToString().ToLowerInvariant(),
        Scan: runtime.Info?.ScanFindings.ToList() ?? [],
        IsolationNotGuaranteed: runtime.Info?.IsolationNotGuaranteed ?? false,
        Control: runtime.ControlState,
        LastUnload: runtime.LastUnload,
        SampleRate: options.SampleRate,
        QueueDepth: scheduler.QueueDepth,
        QueueCapacity: options.QueueCapacity,
        Breaker: breaker.State.ToString().ToLowerInvariant(),
        BreakerOpenUntil: breaker.OpenUntil,
        HeapGrowthMb: budget.GrowthBytes / (1024 * 1024),
        MemoryBudgetMb: options.MemoryBudgetMb,
        Counts: new StatusCounts(
            counters.RecordedCount,
            counters.IneligibleCount,
            counters.DroppedCount,
            counters.CompletedCount,
            counters.FailedCount,
            counters.SkippedCount,
            runtime.ReportExchanges));
}
