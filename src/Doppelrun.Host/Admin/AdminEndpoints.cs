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
        if (maxBody > 0 && ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = maxBody;
        }

        if (ctx.Request.ContentLength > Math.Max(maxBody, 0) && maxBody > 0)
        {
            return Problem(413, "too_large", $"uploads are limited to {maxBody / (1024 * 1024)} MiB");
        }

        byte[] body;
        using (var buffer = new MemoryStream())
        {
            await ctx.Request.Body.CopyToAsync(buffer, ctx.RequestAborted).ConfigureAwait(false);
            if (maxBody >= 0 && buffer.Length > Math.Max(maxBody, 1024 * 1024))
            {
                return Problem(413, "too_large", "request body too large");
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
        CandidateManifest manifest;
        try
        {
            using var stream = new MemoryStream(zip, writable: false);
            manifest = CandidateArchive.Extract(stream, directory);
        }
        catch (Exception e) when (e is CandidateLoadException or InvalidDataException)
        {
            var reason = e is CandidateLoadException c ? c.Reason : "archive_rejected";
            return Problem(400, reason, e.Message);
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
            runtime.Refused(info, "unsafe: the IL scan found I/O that bypasses dependency injection");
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
