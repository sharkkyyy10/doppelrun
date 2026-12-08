using System.Globalization;
using System.Text.Json;
using Doppelrun.Contracts;
using Doppelrun.Core;
using Doppelrun.Core.Report;
using Doppelrun.Host.Admin;
using Doppelrun.Host.Candidate;
using Doppelrun.Host.Run;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Doppelrun.Host;

/// <summary>The HMAC-authenticated admin endpoints under <c>/_doppelrun</c>.</summary>
public static class AdminEndpoints
{
    /// <summary>Largest accepted upload, compressed.</summary>
    public const long MaxUploadBytes = 256L * 1024 * 1024;

    /// <summary>Largest accepted body on the other admin endpoints.</summary>
    public const long MaxControlBodyBytes = 1024 * 1024;

    /// <summary>
    /// Maps <c>PUT|DELETE /_doppelrun/candidate</c>, <c>GET /_doppelrun/status</c> and <c>GET /_doppelrun/report</c>.
    /// Nothing is mapped when <see cref="DoppelrunOptions.AdminKey"/> is empty, or inside a candidate.
    /// </summary>
    public static IEndpointRouteBuilder MapDoppelrunAdmin(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var services = endpoints.ServiceProvider;
        var options = services.GetRequiredService<IOptions<DoppelrunOptions>>().Value;
        if (string.IsNullOrEmpty(options.AdminKey) || services.GetService<CandidateMarker>() is not null)
        {
            return endpoints;
        }

        var auth = new HmacAuth(options.AdminKey, services.GetRequiredService<TimeProvider>());
        var group = endpoints.MapGroup("/_doppelrun");
        group.MapPut("/candidate", (Func<HttpContext, Task<IResult>>)(ctx => Authenticated(ctx, auth, MaxUploadBytes, body => PushAsync(ctx, body))));
        group.MapDelete("/candidate", (Func<HttpContext, Task<IResult>>)(ctx => Authenticated(ctx, auth, 0, async _ =>
        {
            var runtime = ctx.RequestServices.GetRequiredService<DoppelrunRuntime>();
            var unload = await runtime.UnloadAsync(ctx.RequestAborted).ConfigureAwait(false);
            return Json(new { unload, status = StatusOf(ctx) });
        })));
        group.MapGet("/status", (Func<HttpContext, Task<IResult>>)(ctx => Authenticated(ctx, auth, 0, _ => Task.FromResult(Json(StatusOf(ctx))))));
        group.MapGet("/report", (Func<HttpContext, Task<IResult>>)(ctx => Authenticated(ctx, auth, 0, _ =>
        {
            DateTimeOffset? since = null;
            var raw = ctx.Request.Query["since"].ToString();
            if (raw.Length > 0)
            {
                if (!DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                {
                    return Task.FromResult(Problem(400, "bad_since", "since must be an ISO-8601 instant"));
                }

                since = parsed;
            }

            var runtime = ctx.RequestServices.GetRequiredService<DoppelrunRuntime>();
            var time = ctx.RequestServices.GetRequiredService<TimeProvider>();
            var report = runtime.BuildReport(since, time.GetUtcNow());
            return Task.FromResult(Results.Text(ReportJson.Serialize(report), "application/json"));
        })));
        return endpoints;
    }

    private static async Task<IResult> Authenticated(HttpContext ctx, HmacAuth auth, long maxBody, Func<byte[], Task<IResult>> handler)
    {
        // Cheap checks first: a request without a fresh, well-formed signature is refused before any body is read.
        if (auth.PreCheck(ctx.Request) is { } early)
        {
            return Problem(401, "unauthorized", early);
        }

        var cap = maxBody > 0 ? maxBody : MaxControlBodyBytes;
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = cap;
        }

        if (ctx.Request.ContentLength > cap)
        {
            return Problem(413, "too_large", $"the body is limited to {cap / (1024 * 1024)} MiB");
        }

        byte[] body;
        using (var buffer = new MemoryStream())
        {
            var chunk = new byte[81920];
            int read;
            while ((read = await ctx.Request.Body.ReadAsync(chunk, ctx.RequestAborted).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > cap)
                {
                    return Problem(413, "too_large", $"the body is limited to {cap / (1024 * 1024)} MiB");
                }

                await buffer.WriteAsync(chunk.AsMemory(0, read), ctx.RequestAborted).ConfigureAwait(false);
            }

            body = buffer.ToArray();
        }

        if (auth.Verify(ctx.Request, body) is { } failure)
        {
            return Problem(401, "unauthorized", failure);
        }

        return await handler(body).ConfigureAwait(false);
    }

    private static async Task<IResult> PushAsync(HttpContext ctx, byte[] zip)
    {
        var options = ctx.RequestServices.GetRequiredService<IOptions<DoppelrunOptions>>().Value;
        var runtime = ctx.RequestServices.GetRequiredService<DoppelrunRuntime>();
        var sha = Hashing.Sha256Hex(zip);
        var directory = Path.Combine(options.CandidateRoot, sha);
        var staging = Path.Combine(options.CandidateRoot, ".staging-" + Guid.NewGuid().ToString("N"));
        CandidateManifest manifest;
        try
        {
            // Unpack into a private staging directory first: the directory named by the hash may belong to the
            // candidate that is running right now (the same zip pushed again), and must not be touched under it.
            using var stream = new MemoryStream(zip, writable: false);
            manifest = CandidateArchive.Extract(stream, staging);
            if (Directory.Exists(directory))
            {
                CandidateArchive.TryDelete(staging);
            }
            else
            {
                try
                {
                    Directory.Move(staging, directory);
                }
                catch (IOException) when (Directory.Exists(directory))
                {
                    CandidateArchive.TryDelete(staging);
                }
            }
        }
        catch (CandidateLoadException e)
        {
            return Problem(400, e.Reason, e.Message);
        }

        var scan = IlSafetyScan.Scan(directory, options.ScanAllowList);
        var info = new CandidateInfo
        {
            Label = manifest.Label,
            Sha = sha,
            ScanFindings = [.. scan.Findings.Where(f => !f.Allowed).Select(f => f.ToString())],
            IsolationNotGuaranteed = scan.HasUnsafeIo && options.ScanPolicy == ScanPolicy.Report,
        };
        if (scan.HasUnsafeIo && options.ScanPolicy == ScanPolicy.Strict)
        {
            await runtime.RefusedAsync(info, "unsafe: the IL scan found I/O that bypasses dependency injection", ctx.RequestAborted).ConfigureAwait(false);
            return Json(new { error = "unsafe", message = "the IL scan found I/O that bypasses dependency injection", scan = info.ScanFindings, status = StatusOf(ctx) }, 422);
        }

        try
        {
            await runtime.PushAsync(directory, manifest.Entry, info, ctx.RequestAborted).ConfigureAwait(false);
        }
        catch (CandidateLoadException e)
        {
            return Json(new { error = e.Reason, message = e.Message, status = StatusOf(ctx) }, e.Reason == "blocked_by_leak" ? 409 : 422);
        }

        return Json(StatusOf(ctx));
    }

    private static StatusSnapshot StatusOf(HttpContext ctx)
    {
        var s = ctx.RequestServices;
        return Status.Snapshot(
            s.GetRequiredService<DoppelrunRuntime>(),
            s.GetRequiredService<Scheduler>(),
            s.GetRequiredService<CircuitBreaker>(),
            s.GetRequiredService<Budget>(),
            s.GetRequiredService<DoppelrunCounters>(),
            s.GetRequiredService<IOptions<DoppelrunOptions>>().Value);
    }

    private static IResult Json(object value, int status = 200) =>
        Results.Text(JsonSerializer.Serialize(value, ReportJson.Options), "application/json", statusCode: status);

    private static IResult Problem(int status, string error, string message) => Json(new { error, message }, status);
}
