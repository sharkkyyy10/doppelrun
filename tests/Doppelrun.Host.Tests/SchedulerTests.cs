using System.Diagnostics;
using Doppelrun.Contracts;
using Doppelrun.Host.Run;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Doppelrun.Host.Tests;

/// <summary>A candidate implemented by a delegate.</summary>
internal sealed class FakeCandidate(Func<WireRequest, CancellationToken, Task<WireResponse>> handle) : ICandidate
{
    public Task<WireResponse> HandleAsync(WireRequest request, Tape tape, CancellationToken cancellationToken) => handle(request, cancellationToken);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeSource : ICandidateSource
{
    public List<Exchange> Done { get; } = [];

    public CandidateSlot? Candidate { get; set; }

    public CandidateSlot? Control { get; set; }

    public void Completed(Exchange exchange)
    {
        lock (Done)
        {
            Done.Add(exchange);
        }
    }
}

public sealed class SchedulerTests
{
    private static Exchange NewExchange(int i) => new()
    {
        Id = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Sequence = i,
        Endpoint = "/x",
        Request = new WireRequest { ExchangeId = "x", Method = "GET", PathAndQuery = "/x" },
        Tape = new Tape { ElapsedMs = 1 },
        Primary = new WireResponse { Status = 200 },
    };

    private static (Scheduler Scheduler, DoppelrunCounters Counters, CircuitBreaker Breaker) Create(FakeSource source, Action<DoppelrunOptions>? configure = null)
    {
        var options = new DoppelrunOptions();
        configure?.Invoke(options);
        var counters = new DoppelrunCounters();
        var breaker = new CircuitBreaker(TimeProvider.System);
        return (new Scheduler(Options.Create(options), source, breaker, new Budget(options), counters), counters, breaker);
    }

    private static CandidateSlot Slot(Func<WireRequest, CancellationToken, Task<WireResponse>> handle) => new(new FakeCandidate(handle));

    [Fact]
    public async Task Exchanges_run_through_candidate_and_control_and_complete()
    {
        var source = new FakeSource
        {
            Candidate = Slot((_, _) => Task.FromResult(new WireResponse { Status = 201, ElapsedMs = 1 })),
            Control = Slot((_, _) => Task.FromResult(new WireResponse { Status = 200, ElapsedMs = 1 })),
        };
        var (scheduler, counters, _) = Create(source);
        await scheduler.StartAsync(CancellationToken.None);
        Assert.True(scheduler.IsAccepting);
        for (var i = 0; i < 20; i++)
        {
            scheduler.Enqueue(NewExchange(i));
        }

        await scheduler.WaitForIdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await scheduler.StopAsync(CancellationToken.None);
        Assert.Equal(20, source.Done.Count);
        Assert.All(source.Done, e => Assert.Equal((201, 200), (e.Candidate!.Status, e.Control!.Status)));
        Assert.Equal(20, counters.CompletedCount);
    }

    [Fact]
    public async Task A_candidate_that_hangs_times_out_as_an_error()
    {
        var source = new FakeSource { Candidate = Slot((_, _) => new TaskCompletionSource<WireResponse>().Task) };
        var (scheduler, counters, _) = Create(source, o => o.ExchangeTimeout = TimeSpan.FromMilliseconds(150));
        await scheduler.StartAsync(CancellationToken.None);
        scheduler.Enqueue(NewExchange(1));
        await scheduler.WaitForIdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await scheduler.StopAsync(CancellationToken.None);
        Assert.StartsWith("System.TimeoutException", Assert.Single(source.Done).Candidate!.Error, StringComparison.Ordinal);
        Assert.Equal(1, counters.FailedCount);
    }

    [Fact]
    public async Task A_full_queue_drops_the_oldest_exchange_and_counts_it()
    {
        var gate = new TaskCompletionSource();
        var entered = new TaskCompletionSource();
        var source = new FakeSource
        {
            Candidate = Slot(async (_, _) =>
            {
                entered.TrySetResult();
                await gate.Task;
                return new WireResponse { Status = 200 };
            }),
        };
        var (scheduler, counters, _) = Create(source, o =>
        {
            o.MaxConcurrency = 1;
            o.QueueCapacity = 2;
            o.ControlTwin = false;
        });
        await scheduler.StartAsync(CancellationToken.None);
        scheduler.Enqueue(NewExchange(0));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 1; i <= 4; i++)
        {
            scheduler.Enqueue(NewExchange(i));
        }

        Assert.Equal(2, counters.DroppedCount);
        gate.SetResult();
        await scheduler.WaitForIdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await scheduler.StopAsync(CancellationToken.None);
        Assert.Equal(["0", "3", "4"], source.Done.Select(e => e.Id).Order());
    }

    [Fact]
    public async Task A_failing_candidate_opens_the_breaker_and_mirroring_stops()
    {
        var source = new FakeSource { Candidate = Slot((_, _) => throw new InvalidOperationException("boom")) };
        var (scheduler, _, breaker) = Create(source);
        await scheduler.StartAsync(CancellationToken.None);
        for (var i = 0; i < CircuitBreaker.MinimumSamples; i++)
        {
            scheduler.Enqueue(NewExchange(i));
        }

        await scheduler.WaitForIdleAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        await scheduler.StopAsync(CancellationToken.None);
        Assert.Equal(BreakerState.Open, breaker.State);
        Assert.False(scheduler.IsAccepting);
        Assert.All(source.Done, e => Assert.StartsWith("System.InvalidOperationException: boom", e.Candidate!.Error, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_hand_off_never_delays_the_client_even_with_a_stalled_candidate()
    {
        var stalled = new FakeSource { Candidate = Slot((_, _) => new TaskCompletionSource<WireResponse>().Task) };
        await using var mirrored = await TestApp.StartAsync(
            o =>
            {
                o.MaxConcurrency = 1;
                o.QueueCapacity = 4;
                o.ExchangeTimeout = TimeSpan.FromMinutes(5);
            },
            services: s => s.AddSingleton<ICandidateSource>(stalled),
            captureSink: false);
        await using var plain = await TestApp.StartAsync(o => o.SampleRate = 0, captureSink: false);

        var withDoppelrun = await MedianLatencyAsync(mirrored.Client);
        var without = await MedianLatencyAsync(plain.Client);
        Assert.True(mirrored.Services.GetRequiredService<DoppelrunCounters>().RecordedCount >= 200);
        Assert.True(Math.Abs(withDoppelrun - without) < 2.0, $"median latency {withDoppelrun:0.000} ms with a stalled candidate vs {without:0.000} ms without");
    }

    private static async Task<double> MedianLatencyAsync(HttpClient client)
    {
        for (var i = 0; i < 30; i++)
        {
            await client.GetAsync($"/items/{(i % 3) + 1}");
        }

        var times = new List<double>();
        for (var i = 0; i < 200; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/items/{(i % 3) + 1}");
            request.Headers.Add("traceparent", $"00-{i + 1:x32}-00f067aa0ba902b7-01");
            var clock = Stopwatch.StartNew();
            using var response = await client.SendAsync(request);
            await response.Content.ReadAsByteArrayAsync();
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        return times[times.Count / 2];
    }
}

public sealed class BreakerAndBudgetTests
{
    [Fact]
    public void The_breaker_opens_above_half_errors_and_closes_after_sixty_seconds()
    {
        var time = new FakeTimeProvider();
        var breaker = new CircuitBreaker(time);
        for (var i = 0; i < 10; i++)
        {
            breaker.Record(failed: i % 2 == 0, 1, 1);
        }

        Assert.Equal(BreakerState.Closed, breaker.State);
        breaker.Record(failed: true, 1, 1);
        Assert.Equal(BreakerState.Open, breaker.State);
        Assert.Equal(time.GetUtcNow() + CircuitBreaker.OpenFor, breaker.OpenUntil);
        time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(BreakerState.Open, breaker.State);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(BreakerState.Closed, breaker.State);
        Assert.Equal(1, breaker.Trips);
    }

    [Fact]
    public void The_breaker_needs_a_minimum_of_samples()
    {
        var breaker = new CircuitBreaker(new FakeTimeProvider());
        for (var i = 0; i < CircuitBreaker.MinimumSamples - 1; i++)
        {
            breaker.Record(failed: true, 1, 1);
        }

        Assert.Equal(BreakerState.Closed, breaker.State);
    }

    [Theory]
    [InlineData(40, false)]
    [InlineData(60, true)]
    public void The_breaker_opens_when_candidate_p95_exceeds_five_times_the_primary(double candidateMs, bool opens)
    {
        var breaker = new CircuitBreaker(new FakeTimeProvider());
        for (var i = 0; i < CircuitBreaker.Window - 1; i++)
        {
            breaker.Record(false, candidateMs, 10);
        }

        Assert.Equal(BreakerState.Closed, breaker.State);
        breaker.Record(false, candidateMs, 10);
        Assert.Equal(opens ? BreakerState.Open : BreakerState.Closed, breaker.State);
    }

    [Fact]
    public void A_fixed_replay_overhead_on_a_fast_endpoint_does_not_open_the_breaker()
    {
        var breaker = new CircuitBreaker(new FakeTimeProvider());
        for (var i = 0; i < CircuitBreaker.Window; i++)
        {
            breaker.Record(false, 3, 0.3);
        }

        Assert.Equal(BreakerState.Closed, breaker.State);
    }

    [Fact]
    public void Warm_up_successes_still_count_towards_the_error_rate()
    {
        var breaker = new CircuitBreaker(new FakeTimeProvider());
        for (var i = 0; i < 50; i++)
        {
            breaker.Record(failed: i % 5 == 0, 1, 1, warmup: true);
        }

        Assert.Equal(BreakerState.Closed, breaker.State);
    }

    [Fact]
    public void Warm_up_exchanges_never_count_towards_latency()
    {
        var breaker = new CircuitBreaker(new FakeTimeProvider());
        for (var i = 0; i < 10; i++)
        {
            breaker.Record(false, 900, 1, warmup: true);
        }

        for (var i = 0; i < CircuitBreaker.Window; i++)
        {
            breaker.Record(false, 2, 1);
        }

        Assert.Equal(BreakerState.Closed, breaker.State);
    }

    [Fact]
    public void The_budget_pauses_when_the_heap_grows_past_it()
    {
        long heap = 100L << 20;
        var budget = new Budget(new DoppelrunOptions { MemoryBudgetMb = 256 }, () => heap);
        Assert.True(budget.WithinBudget);
        heap += 256L << 20;
        Assert.True(budget.WithinBudget);
        heap += 1;
        Assert.False(budget.WithinBudget);
    }
}
