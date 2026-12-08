namespace Doppelrun.Host.Run;

/// <summary>State of the circuit breaker.</summary>
public enum BreakerState
{
    /// <summary>Mirroring runs.</summary>
    Closed,

    /// <summary>Mirroring is paused until <see cref="CircuitBreaker.OpenUntil"/>.</summary>
    Open,
}

/// <summary>
/// Pauses mirroring for 60 s when, over the last 50 exchanges, the candidate's error rate is above 50% or its p95
/// latency is above 5× the primary's. Thread-safe.
/// </summary>
internal sealed class CircuitBreaker(TimeProvider time)
{
    public const int Window = 50;
    public const int MinimumSamples = 10;

    /// <summary>The candidate's p95 must also exceed the primary's by this much: a fixed replay overhead on a
    /// sub-millisecond endpoint is not a threat to the process.</summary>
    public const double MinimumGapMs = 20;
    public static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly Queue<(bool Failed, double CandidateMs, double PrimaryMs, bool Warmup)> _samples = new();
    private DateTimeOffset? _openUntil;

    public BreakerState State
    {
        get
        {
            lock (_gate)
            {
                return IsOpen() ? BreakerState.Open : BreakerState.Closed;
            }
        }
    }

    public DateTimeOffset? OpenUntil
    {
        get
        {
            lock (_gate)
            {
                return IsOpen() ? _openUntil : null;
            }
        }
    }

    public int Trips { get; private set; }

    /// <summary>
    /// Records one exchange outcome and opens the breaker when a threshold is crossed. The error rate is judged from
    /// <see cref="MinimumSamples"/> exchanges; latency only over a full window, and never from a warm-up exchange (the
    /// first one of an endpoint, which pays the candidate's JIT cost).
    /// </summary>
    public void Record(bool failed, double candidateMs, double primaryMs, bool warmup = false)
    {
        lock (_gate)
        {
            if (IsOpen())
            {
                return;
            }

            _samples.Enqueue((failed, candidateMs, primaryMs, warmup));
            while (_samples.Count > Window)
            {
                _samples.Dequeue();
            }

            if (_samples.Count < MinimumSamples)
            {
                return;
            }

            var errorRate = _samples.Count(s => s.Failed) / (double)_samples.Count;
            // Warm-up exchanges count towards the error rate but never towards latency.
            var steady = _samples.Where(s => !s.Warmup).ToList();
            var ok = steady.Where(s => !s.Failed).ToList();
            var slow = false;
            if (steady.Count >= Window && ok.Count >= MinimumSamples)
            {
                var candidateP95 = P95(ok.Select(s => s.CandidateMs));
                var primaryP95 = P95(ok.Select(s => s.PrimaryMs));
                slow = candidateP95 > 5 * primaryP95 && candidateP95 - primaryP95 > MinimumGapMs;
            }
            if (errorRate > 0.5 || slow)
            {
                _openUntil = time.GetUtcNow() + OpenFor;
                _samples.Clear();
                Trips++;
            }
        }
    }

    private bool IsOpen()
    {
        if (_openUntil is { } until && time.GetUtcNow() >= until)
        {
            _openUntil = null;
        }

        return _openUntil is not null;
    }

    private static double P95(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(0.95 * sorted.Count) - 1, 0, sorted.Count - 1)];
    }
}
