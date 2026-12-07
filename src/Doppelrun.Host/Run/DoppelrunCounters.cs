namespace Doppelrun.Host.Run;

/// <summary>Process-wide counters shown in <c>/_doppelrun/status</c>.</summary>
internal sealed class DoppelrunCounters
{
    private long _recorded;
    private long _ineligible;
    private long _dropped;
    private long _completed;
    private long _failed;
    private long _skipped;

    public long RecordedCount => Interlocked.Read(ref _recorded);

    public long IneligibleCount => Interlocked.Read(ref _ineligible);

    public long DroppedCount => Interlocked.Read(ref _dropped);

    public long CompletedCount => Interlocked.Read(ref _completed);

    public long FailedCount => Interlocked.Read(ref _failed);

    public long SkippedCount => Interlocked.Read(ref _skipped);

    public void Recorded() => Interlocked.Increment(ref _recorded);

    public void Ineligible() => Interlocked.Increment(ref _ineligible);

    public void Dropped() => Interlocked.Increment(ref _dropped);

    public void Completed() => Interlocked.Increment(ref _completed);

    public void Failed() => Interlocked.Increment(ref _failed);

    public void Skipped() => Interlocked.Increment(ref _skipped);
}
