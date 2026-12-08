using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Doppelrun.E2E.Tests;

/// <summary>A real local tax service on a loopback port (so the primary's calls go through sockets).</summary>
internal sealed class TaxService : IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _calls;

    private TaxService(WebApplication app) => _app = app;

    public int Calls => Volatile.Read(ref _calls);

    public string BaseUrl { get; private set; } = "";

    public static async Task<TaxService> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        var app = builder.Build();
        var service = new TaxService(app);
        app.MapGet("/rate", (string country) =>
        {
            Interlocked.Increment(ref service._calls);
            return Results.Json(new { rate = Traffic.TrafficPlan.RateFor(country) });
        });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        service.BaseUrl = address.TrimEnd('/') + "/";
        return service;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

/// <summary>Records every outgoing HTTP request made through HttpClient in this process.</summary>
internal sealed class OutgoingHttp : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private readonly IDisposable _all;
    private readonly List<IDisposable> _subscriptions = [];
    private readonly ConcurrentQueue<Uri> _requests = new();

    public OutgoingHttp() => _all = DiagnosticListener.AllListeners.Subscribe(this);

    public bool Recording { get; set; }

    public IReadOnlyCollection<Uri> Requests => _requests;

    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == "HttpHandlerDiagnosticListener")
        {
            lock (_subscriptions)
            {
                _subscriptions.Add(value.Subscribe(this, (_, _, _) => true));
            }
        }
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (Recording && value.Key == "System.Net.Http.HttpRequestOut.Start"
            && value.Value?.GetType().GetProperty("Request")?.GetValue(value.Value) is HttpRequestMessage { RequestUri: { } uri })
        {
            _requests.Enqueue(uri);
        }
    }

    public void OnCompleted()
    {
    }

    public void OnError(Exception error)
    {
    }

    public void Dispose()
    {
        _all.Dispose();
        lock (_subscriptions)
        {
            _subscriptions.ForEach(s => s.Dispose());
        }
    }
}

internal static class Repo
{
    public static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "doppelrun.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("repository root not found");
    }

    public static async Task PublishAsync(string project, string output)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // No MSBuild process may outlive the publish: reusable worker nodes inherit the redirected output and keep it
        // open until their 15-minute idle timeout, which stalled CI runs where two test assemblies publish at once.
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        info.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (var a in new[] { "publish", Path.Combine(Root(), project), "-c", "Release", "--no-build", "-o", output, "--nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false" })
        {
            info.ArgumentList.Add(a);
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(limit.Token);
            await Task.WhenAll(stdout, stderr).WaitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"publish of {project} did not finish within 5 minutes");
        }

        Assert.True(process.ExitCode == 0, $"publish of {project} failed:\n{await stdout}\n{await stderr}");
    }

    public static double Percentile(List<double> values, double p)
    {
        var sorted = values.Order().ToList();
        return sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
    }

    public static string Ms(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);
}
