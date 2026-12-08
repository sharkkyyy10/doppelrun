using System.Diagnostics;
using Doppelrun.Contracts;
using Doppelrun.Host.Run;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Doppelrun.Host.Record;

/// <summary>
/// First in the pipeline. Decides sampling up front; for a sampled request it buffers the body, scopes a
/// <see cref="TapeBuilder"/> to the request, tees the response and, once the response has been sent
/// (<see cref="HttpResponse.OnCompleted(Func{Task})"/>), hands the exchange to the scheduler.
/// </summary>
internal sealed class DoppelrunMiddleware(
    RequestDelegate next,
    IOptions<DoppelrunOptions> options,
    IExchangeSink sink,
    DoppelrunCounters counters,
    TimeProvider time)
{
    private readonly DoppelrunOptions _options = options.Value;
    private long _sequence;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!sink.IsAccepting || !_options.Eligible(context))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var traceId = Sampler.TraceId(context);
        if (!Sampler.ShouldSample(traceId, _options.SampleRate, _options.SamplingSeed))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var body = await BufferBodyAsync(context.Request, _options.MaxBodyBytes, context.RequestAborted).ConfigureAwait(false);
        if (body is null)
        {
            counters.Ineligible();
            await next(context).ConfigureAwait(false);
            return;
        }

        var tape = new TapeBuilder(time.GetUtcNow(), _options.MaxTapeRows, _options.MaxBodyBytes);
        var originalBody = context.Response.Body;
        var tee = new TeeStream(originalBody, _options.MaxBodyBytes);
        var sequence = Interlocked.Increment(ref _sequence);
        var clock = Stopwatch.StartNew();
        var elapsed = TimeSpan.Zero;
        context.Response.OnCompleted(() =>
        {
            Complete(context, traceId, sequence, body, tape, tee, elapsed.TotalMilliseconds);
            return Task.CompletedTask;
        });

        context.Response.Body = tee;
        TapeBuilder.Current = tape;
        try
        {
            await next(context).ConfigureAwait(false);
            await tee.FlushAsync(context.RequestAborted).ConfigureAwait(false);
        }
        finally
        {
            TapeBuilder.Current = null;
            context.Response.Body = originalBody;
            elapsed = clock.Elapsed;
        }
    }

    private void Complete(HttpContext context, string traceId, long sequence, byte[] body, TapeBuilder builder, TeeStream tee, double elapsedMs)
    {
        try
        {
            var tape = builder.Build(elapsedMs);
            if (tape.Overflowed || tee.Overflowed)
            {
                counters.Ineligible();
                return;
            }

            var request = context.Request;
            var endpoint = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? request.Path.Value ?? "/";
            if (!endpoint.StartsWith('/'))
            {
                endpoint = "/" + endpoint;
            }

            var exchange = new Exchange
            {
                Id = traceId,
                Sequence = sequence,
                At = tape.StartedAt,
                Endpoint = endpoint,
                Request = new WireRequest
                {
                    ExchangeId = traceId,
                    Method = request.Method,
                    PathAndQuery = request.Path.Value + request.QueryString.Value,
                    Headers = [.. request.Headers.SelectMany(h => h.Value.Select(v => new Header(h.Key, v ?? string.Empty)))],
                    Body = body,
                },
                Tape = tape,
                Primary = new WireResponse
                {
                    Status = context.Response.StatusCode,
                    Headers = [.. context.Response.Headers.SelectMany(h => h.Value.Select(v => new Header(h.Key, v ?? string.Empty)))],
                    Body = tee.Captured(),
                    Intents = tape.Intents,
                    ElapsedMs = elapsedMs,
                },
            };
            counters.Recorded();
            sink.Enqueue(exchange);
        }
        finally
        {
            tee.Dispose();
        }
    }

    /// <summary>Reads the request body (rewinding it for the app); returns <c>null</c> when it exceeds <paramref name="limit"/>.</summary>
    internal static async Task<byte[]?> BufferBodyAsync(HttpRequest request, int limit, CancellationToken cancellationToken)
    {
        if (request.ContentLength > limit)
        {
            return null;
        }

        // No bufferLimit: it would also cap what the app itself may read (a chunked body over the limit would then
        // throw inside the primary). Only the copy below is bounded.
        request.EnableBuffering(bufferThreshold: 64 * 1024);
        using var copy = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        try
        {
            while ((read = await request.Body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (copy.Length + read > limit)
                {
                    request.Body.Position = 0;
                    return null;
                }

                await copy.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            return null;
        }

        request.Body.Position = 0;
        return copy.ToArray();
    }
}
