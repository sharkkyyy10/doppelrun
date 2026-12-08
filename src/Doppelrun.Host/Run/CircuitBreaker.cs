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
    public static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    private readonly Queue<(bool Failed, double CandidateMs, double PrimaryMs)> _samples = new();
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

    /// <summary>Records one exchange outcome and opens the breaker when a threshold is crossed.</summary>
    public void Record(bool failed, double candidateMs, double primaryMs)
    {
        lock (_gate)
        {
            if (IsOpen())
            {
                return;
            }

            _samples.Enqueue((failed, candidateMs, primaryMs));
            while (_samples.Count > Window)
            {
                _samples.Dequeue();
            }

            if (_samples.Count < MinimumSamples)
            {
                return;
            }

            var errorRate = _samples.Count(s => s.Failed) / (double)_samples.Count;
            var ok = _samples.Where(s => !s.Failed).ToList();
            var slow = ok.Count >= MinimumSamples
                && P95(ok.Select(s => s.CandidateMs)) > 5 * Math.Max(P95(ok.Select(s => s.PrimaryMs)), 0.001);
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
