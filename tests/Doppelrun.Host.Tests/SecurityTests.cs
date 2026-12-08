using System.IO.Compression;
using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Core;
using Doppelrun.Core.Admin;
using Doppelrun.Host.Admin;
using Doppelrun.Host.Candidate;
using Microsoft.Extensions.Time.Testing;

namespace Doppelrun.Host.Tests;

public sealed class HmacTests
{
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("payload");

    private static (HmacAuth Auth, FakeTimeProvider Time) Create()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        return (new HmacAuth("secret-key", time), time);
    }

    private static string Sign(long ts, string key = "secret-key", string path = "/_doppelrun/status") =>
        AdminSignature.Sign(key, "GET", path, Hashing.Sha256Hex(Body), ts);

    [Fact]
    public void A_good_signature_is_accepted()
    {
        var (auth, time) = Create();
        var ts = time.GetUtcNow().ToUnixTimeSeconds();
        Assert.Null(auth.Verify("GET", "/_doppelrun/status", Body, Sign(ts), ts.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void A_bad_signature_is_rejected()
    {
        var (auth, time) = Create();
        var ts = time.GetUtcNow().ToUnixTimeSeconds();
        var t = ts.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("bad signature", auth.Verify("GET", "/_doppelrun/status", Body, Sign(ts, key: "other"), t));
        Assert.Equal("bad signature", auth.Verify("GET", "/_doppelrun/report", Body, Sign(ts), t));
        Assert.Equal("bad signature", auth.Verify("GET", "/_doppelrun/status", "tampered"u8, Sign(ts), t));
    }

    [Fact]
    public void A_stale_timestamp_is_rejected_beyond_five_minutes()
    {
        var (auth, time) = Create();
        var old = time.GetUtcNow().AddSeconds(-301).ToUnixTimeSeconds();
        var edge = time.GetUtcNow().AddSeconds(-300).ToUnixTimeSeconds();
        Assert.Equal("stale timestamp", auth.Verify("GET", "/_doppelrun/status", Body, Sign(old), old.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Null(auth.Verify("GET", "/_doppelrun/status", Body, Sign(edge), edge.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void A_replayed_request_is_rejected_for_ten_minutes()
    {
        var (auth, time) = Create();
        var ts = time.GetUtcNow().ToUnixTimeSeconds();
        var t = ts.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Null(auth.Verify("GET", "/_doppelrun/status", Body, Sign(ts), t));
        Assert.Equal("replayed request", auth.Verify("GET", "/_doppelrun/status", Body, Sign(ts), t));
    }

    [Fact]
    public void Signatures_are_remembered_for_the_whole_accepted_window()
    {
        Assert.True(HmacAuth.NonceWindow >= (2 * AdminSignature.MaxSkew) + TimeSpan.FromSeconds(1));
        var (auth, time) = Create();
        var ts = time.GetUtcNow().AddSeconds(300).ToUnixTimeSeconds();
        var t = ts.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Null(auth.Verify("GET", "/_doppelrun/status", Body, Sign(ts), t));
        time.Advance(TimeSpan.FromSeconds(600));
        Assert.Equal("replayed request", auth.Verify("GET", "/_doppelrun/status", Body, Sign(ts), t));
    }

    [Fact]
    public void Missing_headers_are_rejected()
    {
        var (auth, _) = Create();
        Assert.Equal("missing signature or timestamp", auth.Verify("GET", "/x", Body, null, null));
        Assert.Equal("bad timestamp", auth.Verify("GET", "/x", Body, "sha256=00", "soon"));
    }
}

public sealed class ArchiveTests
{
    private static MemoryStream Zip(params (string Name, byte[] Data)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var e = zip.CreateEntry(name).Open();
                e.Write(data);
            }
        }

        stream.Position = 0;
        return stream;
    }

    private static readonly (string, byte[]) Manifest = ("doppelrun.json", Encoding.UTF8.GetBytes("""{"entry":"App.dll","label":"v2"}"""));

    private static string Target() => Path.Combine(Path.GetTempPath(), "doppelrun-archive-" + Guid.NewGuid().ToString("N")[..8], "candidate");

    [Fact]
    public void A_valid_archive_is_extracted_with_its_manifest()
    {
        var target = Target();
        var manifest = CandidateArchive.Extract(Zip(Manifest, ("App.dll", [1, 2, 3]), ("wwwroot/a.txt", [4])), target);
        Assert.Equal(new CandidateManifest("App.dll", "v2"), manifest);
        Assert.Equal([4], File.ReadAllBytes(Path.Combine(target, "wwwroot", "a.txt")));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("/etc/evil.txt")]
    public void Zip_slip_paths_are_rejected(string name)
    {
        var target = Target();
        var e = Assert.Throws<CandidateLoadException>(() => CandidateArchive.Extract(Zip(Manifest, (name, [1])), target));
        Assert.Equal("archive_rejected", e.Reason);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(target)!, "evil.txt")));
    }

    [Fact]
    public void More_than_five_thousand_entries_are_rejected()
    {
        var entries = Enumerable.Range(0, CandidateArchive.MaxEntries + 1).Select(i => ($"f{i}", new byte[] { 1 })).ToArray();
        var e = Assert.Throws<CandidateLoadException>(() => CandidateArchive.Extract(Zip(entries), Target()));
        Assert.Contains("5000", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void More_than_200_MiB_unpacked_is_rejected_while_extracting()
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var e = zip.CreateEntry("bomb.bin", CompressionLevel.SmallestSize).Open();
            var zeros = new byte[1024 * 1024];
            for (var i = 0; i < 201; i++)
            {
                e.Write(zeros);
            }
        }

        Assert.True(stream.Length < 2 * 1024 * 1024);
        stream.Position = 0;
        var error = Assert.Throws<CandidateLoadException>(() => CandidateArchive.Extract(stream, Target()));
        Assert.Contains("200 MiB", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"entry":"App.dll"}""")]
    [InlineData("not json")]
    public void Bad_manifests_are_rejected(string json)
    {
        Assert.Equal("archive_rejected", Assert.Throws<CandidateLoadException>(() => CandidateArchive.ReadManifest(json)).Reason);
    }

    [Theory]
    [InlineData("foo", "foo/bar")]
    [InlineData("/", "x")]
    public void Unwritable_or_empty_entry_names_are_rejected_as_archive_errors(string first, string second)
    {
        var target = Target();
        var e = Assert.Throws<CandidateLoadException>(() => CandidateArchive.Extract(Zip(Manifest, (first, [1]), (second, [2])), target));
        Assert.Equal("archive_rejected", e.Reason);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void A_missing_manifest_is_rejected()
    {
        Assert.Contains("doppelrun.json", Assert.Throws<CandidateLoadException>(() => CandidateArchive.Extract(Zip(("App.dll", [1])), Target())).Message, StringComparison.Ordinal);
    }
}

[Collection(CandidateGroup.Name)]
public sealed class IlScanTests(CandidateFixtures fixtures)
{
    [Fact]
    public void Every_forbidden_reference_in_the_unsafe_fixture_is_found()
    {
        var dir = Path.Combine(Path.GetTempPath(), "doppelrun-scan-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var built = Path.Combine(CandidateFixtures.RepoRoot(), "tests/Fixtures/Fixture.Unsafe/bin/Release/net10.0/Fixture.Unsafe.dll");
        File.Copy(built, Path.Combine(dir, "Fixture.Unsafe.dll"));
        var result = IlSafetyScan.Scan(dir);
        Assert.Equal(1, result.AssembliesScanned);
        Assert.True(result.HasUnsafeIo);
        var io = result.Findings.Where(f => f.Kind == ScanKind.Io).Select(f => f.Member).ToHashSet();
        Assert.Contains("System.Net.Http.HttpClient::.ctor", io);
        Assert.Contains("System.Net.Sockets.Socket::.ctor", io);
        Assert.Contains("System.IO.File::WriteAllText", io);
        Assert.Contains("System.IO.FileStream::.ctor", io);
        Assert.Contains("System.Diagnostics.Process::Start", io);
        Assert.Contains("System.Environment::Exit", io);
        Assert.Contains("System.Data.Common.DbConnection::Open", io);
        var noise = result.Findings.Where(f => f.Kind == ScanKind.Noise).Select(f => f.Member).ToHashSet();
        Assert.Equal(["System.DateTime::get_UtcNow", "System.Guid::NewGuid", "System.Random::.ctor"], noise.Order());
    }

    [Fact]
    public void A_clean_app_has_no_findings_and_a_real_publish_output_has_no_unsafe_io()
    {
        Assert.Empty(IlSafetyScan.Scan(fixtures.NoHostPublish).Findings);
        var real = IlSafetyScan.Scan(fixtures.CandidatePublish);
        Assert.False(real.HasUnsafeIo, string.Join("\n", real.Findings.Where(f => !f.Allowed)));
        Assert.True(real.AssembliesScanned > 10);
    }

    [Fact]
    public void The_allow_list_matches_names_and_prefixes()
    {
        Assert.True(CandidateLoadContext.Matches("Microsoft.EntityFrameworkCore.Sqlite", IlSafetyScan.DefaultAllowList));
        Assert.True(CandidateLoadContext.Matches("SQLitePCLRaw.core", IlSafetyScan.DefaultAllowList));
        Assert.False(CandidateLoadContext.Matches("ShopApi", IlSafetyScan.DefaultAllowList));
    }
}
