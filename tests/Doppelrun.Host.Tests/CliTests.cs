using System.IO.Compression;
using Doppelrun.Cli;
using Doppelrun.Core.Report;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Doppelrun.Host.Tests;

[Collection(CandidateGroup.Name)]
public sealed class CliTests(CandidateFixtures fixtures)
{
    private const string Key = "cli-secret-value-0123456789";

    private static async Task<(int Code, string Out, string Err)> Run(HttpMessageHandler? handler, Func<string, string?> env, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = await new CliApp(stdout, stderr, handler, env).RunAsync(args, CancellationToken.None);
        return (code, stdout.ToString(), stderr.ToString());
    }

    private static string? Env(string name) => name == "DOPPELRUN_KEY" ? Key : null;

    private WebApplicationFactory<Program> Primary(string root) => new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseSetting("ConnectionStrings:Fixture", "Data Source=" + Path.Combine(root, "p.db"));
        b.ConfigureTestServices(s => s.Configure<DoppelrunOptions>(o =>
        {
            o.AdminKey = Key;
            o.CandidateRoot = root;
            o.ControlTwin = false;
        }));
    });

    [Fact]
    public async Task Push_status_pull_and_report_work_against_a_live_primary()
    {
        var root = Path.Combine(Path.GetTempPath(), "doppelrun-cli-" + Guid.NewGuid().ToString("N")[..8]);
        await using var primary = Primary(root);
        var handler = primary.Server.CreateHandler();
        var url = primary.Server.BaseAddress.ToString();

        var push = await Run(handler, Env, "push", fixtures.CandidatePublish, "--url", url, "--key-env", "DOPPELRUN_KEY", "--entry", "Fixture.Candidate.dll", "--label", "cli-v2");
        Assert.True(push.Code == 0, push.Out + push.Err);
        Assert.Contains("\"state\": \"loaded\"", push.Out, StringComparison.Ordinal);

        var status = await Run(handler, Env, "status", "--url", url, "--key-env", "DOPPELRUN_KEY");
        Assert.Equal(0, status.Code);
        Assert.Contains("\"label\": \"cli-v2\"", status.Out, StringComparison.Ordinal);

        var file = Path.Combine(root, "report.json");
        var pull = await Run(handler, Env, "pull", "--url", url, "--key-env", "DOPPELRUN_KEY", "--out", file);
        Assert.Equal(0, pull.Code);
        Assert.Empty(ReportValidator.Validate(await File.ReadAllTextAsync(file)));

        var report = await Run(null, Env, "report", file);
        Assert.Equal(0, report.Code);
        Assert.StartsWith("candidate cli-v2: 0 exchanges compared", report.Out, StringComparison.Ordinal);

        foreach (var output in new[] { push, status, pull, report })
        {
            Assert.DoesNotContain(Key, output.Out + output.Err, StringComparison.Ordinal);
        }

        await primary.Services.GetRequiredService<Run.DoppelrunRuntime>().UnloadAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_wrong_key_is_refused_and_never_printed()
    {
        var root = Path.Combine(Path.GetTempPath(), "doppelrun-cli-" + Guid.NewGuid().ToString("N")[..8]);
        await using var primary = Primary(root);
        var result = await Run(primary.Server.CreateHandler(), _ => "the-wrong-key", "status", "--url", primary.Server.BaseAddress.ToString(), "--key-env", "K");
        Assert.Equal(1, result.Code);
        Assert.Contains("bad signature", result.Out, StringComparison.Ordinal);
        Assert.DoesNotContain("the-wrong-key", result.Out + result.Err, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_key_variable_or_bad_arguments_are_usage_errors()
    {
        var missing = await Run(null, _ => null, "status", "--url", "http://localhost:1", "--key-env", "NOPE");
        Assert.Equal(2, missing.Code);
        Assert.Contains("environment variable NOPE is not set", missing.Err, StringComparison.Ordinal);
        Assert.Equal(2, (await Run(null, Env, "frobnicate")).Code);
        Assert.Equal(2, (await Run(null, Env, "status", "--url", "ftp://x", "--key-env", "DOPPELRUN_KEY")).Code);
        Assert.Equal(2, (await Run(null, Env, "pull", "--url")).Code);
    }

    [Fact]
    public async Task The_report_command_summarises_the_committed_demo_report()
    {
        var demo = Path.Combine(CandidateFixtures.RepoRoot(), "site/public/demo/report.json");
        var result = await Run(null, Env, "report", demo);
        Assert.Equal(0, result.Code);
        Assert.Contains("300 exchanges compared", result.Out, StringComparison.Ordinal);
        Assert.Contains("intent UPDATE Products added", result.Out, StringComparison.Ordinal);
        Assert.Contains("masked as noise:", result.Out, StringComparison.Ordinal);
        Assert.Contains("fetch(\"/report.json\")", Viewer.Html(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_upload_zip_is_deterministic_and_carries_the_manifest()
    {
        var a = CliApp.Zip(fixtures.NoHostPublish, "Fixture.NoHost.dll", "x");
        var b = CliApp.Zip(fixtures.NoHostPublish, "Fixture.NoHost.dll", "x");
        Assert.Equal(a, b);
        using var zip = new ZipArchive(new MemoryStream(a));
        using var reader = new StreamReader(zip.GetEntry("doppelrun.json")!.Open());
        Assert.Equal("""{"entry":"Fixture.NoHost.dll","label":"x"}""", reader.ReadToEnd());
    }
}
