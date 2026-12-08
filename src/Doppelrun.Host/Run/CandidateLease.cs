using Doppelrun.Contracts;

namespace Doppelrun.Host.Run;

/// <summary>A candidate that the scheduler may use; leases keep it from being unloaded while an exchange runs.</summary>
internal sealed class CandidateSlot(ICandidate instance)
{
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ICandidate? _instance = instance;
    private int _leases;
    private bool _closing;

    private readonly HashSet<string> _warmEndpoints = new(StringComparer.Ordinal);
    private int _exchanges;

    /// <summary>
    /// True while the candidate is warming up: during its first <see cref="CircuitBreaker.Window"/> exchanges, and on the
    /// first exchange of any endpoint it has not served yet. A freshly loaded build compiles queries, serializers and
    /// code on first use, so these timings say nothing about its steady state.
    /// </summary>
    public bool IsWarmup(string endpoint)
    {
        lock (_gate)
        {
            var first = _warmEndpoints.Add(endpoint);
            return ++_exchanges <= CircuitBreaker.Window || first;
        }
    }

    /// <summary>Takes a lease, or returns <c>null</c> when the slot is closing.</summary>
    public ICandidate? TryEnter()
    {
        lock (_gate)
        {
            if (_closing || _instance is null)
            {
                return null;
            }

            _leases++;
            return _instance;
        }
    }

    public void Exit()
    {
        lock (_gate)
        {
            _leases--;
            if (_closing && _leases == 0)
            {
                _drained.TrySetResult();
            }
        }
    }

    /// <summary>Stops new leases, waits for running ones, and forgets the instance.</summary>
    public async Task CloseAsync(TimeSpan timeout)
    {
        lock (_gate)
        {
            _closing = true;
            if (_leases == 0)
            {
                _drained.TrySetResult();
            }
        }

        try
        {
            await _drained.Task.WaitAsync(timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A candidate ignoring cancellation must not block the unload forever; the verifier will report a leak.
        }

        lock (_gate)
        {
            _instance = null;
        }
    }
}

/// <summary>Where the scheduler gets the current candidate and control twin from.</summary>
internal interface ICandidateSource
{
    CandidateSlot? Candidate { get; }

    CandidateSlot? Control { get; }

    /// <summary>Receives every completed exchange.</summary>
    void Completed(Exchange exchange);
}
