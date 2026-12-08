using System.Threading.Channels;
using Doppelrun.Contracts;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Doppelrun.Host.Run;

/// <summary>
/// Receives exchanges after the primary has answered, in a bounded channel (the oldest is dropped when full), and runs
/// them through the candidate and the control twin on <see cref="DoppelrunOptions.MaxConcurrency"/> workers, under
/// <see cref="DoppelrunOptions.ExchangeTimeout"/>, the circuit breaker and the memory budget.
/// </summary>
internal sealed class Scheduler : BackgroundService, IExchangeSink
{
    private readonly DoppelrunOptions _options;
    private readonly ICandidateSource _source;
    private readonly CircuitBreaker _breaker;
    private readonly Budget _budget;
    private readonly DoppelrunCounters _counters;
    private readonly Channel<Exchange> _queue;
    private long _pending;

    public Scheduler(IOptions<DoppelrunOptions> options, ICandidateSource source, CircuitBreaker breaker, Budget budget, DoppelrunCounters counters)
    {
        _options = options.Value;
        _source = source;
        _breaker = breaker;
        _budget = budget;
        _counters = counters;
        _queue = Channel.CreateBounded<Exchange>(
            new BoundedChannelOptions(Math.Max(1, _options.QueueCapacity))
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleWriter = false,
                SingleReader = false,
            },
            _ =>
            {
                Interlocked.Decrement(ref _pending);
                _counters.Dropped();
            });
    }

    public bool IsAccepting => _source.Candidate is not null && _breaker.State == BreakerState.Closed && _budget.WithinBudget;

    public int QueueDepth => _queue.Reader.CanCount ? _queue.Reader.Count : 0;

    /// <summary>Exchanges queued or running.</summary>
    public long Pending => Interlocked.Read(ref _pending);

    public void Enqueue(Exchange exchange)
    {
        Interlocked.Increment(ref _pending);
        if (!_queue.Writer.TryWrite(exchange))
        {
            Interlocked.Decrement(ref _pending);
            _counters.Dropped();
        }
    }

    /// <summary>Waits until no exchange is queued or running.</summary>
    public async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        while (Pending > 0)
        {
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Math.Max(1, _options.MaxConcurrency)).Select(_ => WorkAsync(stoppingToken)));

    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var exchange in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await RunAsync(exchange, stoppingToken).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task RunAsync(Exchange exchange, CancellationToken stoppingToken)
    {
        var candidate = _source.Candidate;
        if (candidate is null || _breaker.State == BreakerState.Open)
        {
            _counters.Skipped();
            return;
        }

        var response = await ExecuteAsync(candidate, exchange, stoppingToken).ConfigureAwait(false);
        if (response is null)
        {
            _counters.Skipped();
            return;
        }

        exchange.Candidate = response;
        var failed = response.Error is not null;
        _breaker.Record(failed, response.ElapsedMs, exchange.Tape.ElapsedMs, warmup: candidate.IsWarmup(exchange.Endpoint));
        if (_source.Control is { } control)
        {
            exchange.Control = await ExecuteAsync(control, exchange, stoppingToken).ConfigureAwait(false);
        }

        if (failed)
        {
            _counters.Failed();
        }

        _counters.Completed();
        _source.Completed(exchange);
    }

    /// <summary>Runs one exchange on a slot; returns <c>null</c> when the slot is being unloaded.</summary>
    private async Task<WireResponse?> ExecuteAsync(CandidateSlot slot, Exchange exchange, CancellationToken stoppingToken)
    {
        var instance = slot.TryEnter();
        if (instance is null)
        {
            return null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(_options.ExchangeTimeout);
            var run = instance.HandleAsync(exchange.Request, exchange.Tape, timeout.Token);
            instance = null;
            return await run.WaitAsync(_options.ExchangeTimeout, stoppingToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException && !stoppingToken.IsCancellationRequested)
        {
            return new WireResponse { Error = $"System.TimeoutException: the candidate did not answer within {_options.ExchangeTimeout.TotalSeconds:0.###} s", ElapsedMs = _options.ExchangeTimeout.TotalMilliseconds };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new WireResponse { Error = $"{e.GetType().FullName}: {e.Message}" };
        }
        finally
        {
            slot.Exit();
        }
    }
}
