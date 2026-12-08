using System.Diagnostics;
using Doppelrun.Contracts;
using Doppelrun.Host.Candidate;
using Doppelrun.Host.Run;
using Fixture.Candidate;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Doppelrun.Host.Tests;

/// <summary>Publishes the fixture apps once and hosts the candidate fixture as a recording primary.</summary>
public sealed class CandidateFixtures : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "doppelrun-tests-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplicationFactory<Program>? _primary;

    public string CandidatePublish => Path.Combine(_root, "publish-candidate");

    public string NoHostPublish => Path.Combine(_root, "publish-nohost");

    internal CapturingSink Sink { get; } = new();

    internal StubHandler Tax { get; } = new();

    public HttpClient Primary { get; private set; } = null!;

    public string PrimaryDatabase => Path.Combine(_root, "primary.db");

    public static string RepoRoot()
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
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var info = new ProcessStartInfo(dotnet)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // No MSBuild process may outlive the publish: reusable worker nodes inherit the redirected output and keep it
        // open until their 15-minute idle timeout, which stalled CI runs where two test assemblies publish at once.
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        info.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        foreach (var a in new[] { "publish", Path.Combine(RepoRoot(), project), "-c", "Release", "--no-build", "-o", output, "--nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false" })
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

    /// <summary>A fresh copy of a published fixture, so each test owns its candidate directory.</summary>
    public string Copy(string published)
    {
        var target = Path.Combine(_root, "c-" + Guid.NewGuid().ToString("N")[..8]);
        foreach (var file in Directory.EnumerateFiles(published, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(published, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }

        return target;
    }

    /// <summary>Sends a request through the recording primary and returns the recorded exchange.</summary>
    internal async Task<Exchange> RecordAsync(HttpRequestMessage request)
    {
        var before = Sink.Items.Count;
        var response = await Primary.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, $"primary answered {(int)response.StatusCode}");
        for (var i = 0; i < 400 && Sink.Items.Count == before; i++)
        {
            await Task.Delay(25);
        }

        return Sink.Items.Last();
    }

    internal static CandidateLoader Loader(Action<DoppelrunOptions>? configure = null)
    {
        var options = new DoppelrunOptions();
        configure?.Invoke(options);
        return new CandidateLoader(options, "Production");
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        await Task.WhenAll(
            PublishAsync("tests/Fixtures/Fixture.Candidate/Fixture.Candidate.csproj", CandidatePublish),
            PublishAsync("tests/Fixtures/Fixture.NoHost/Fixture.NoHost.csproj", NoHostPublish));

        _primary = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Fixture", "Data Source=" + PrimaryDatabase);
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IExchangeSink>(Sink);
                s.AddHttpClient("tax").ConfigurePrimaryHttpMessageHandler(() => Tax);
            });
        });
        Primary = _primary.CreateClient();
        using var scope = _primary.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FixtureDb>();
        await db.Database.EnsureCreatedAsync();
        db.Products.AddRange(new Product { Name = "kettle", Price = 24.99m }, new Product { Name = "mug", Price = 7.50m });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        Primary.Dispose();
        if (_primary is not null)
        {
            await _primary.DisposeAsync();
        }

        Sink.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Native libraries loaded from a candidate directory stay mapped until the process exits.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

[CollectionDefinition(Name)]
public sealed class CandidateGroup : ICollectionFixture<CandidateFixtures>
{
    public const string Name = "candidates";
}
