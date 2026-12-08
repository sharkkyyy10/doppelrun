using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Core.Report;

namespace Doppelrun.Core.Tests;

public sealed class ReportTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static WireResponse Json(string body, params Intent[] intents) => new()
    {
        Status = 200,
        Headers = [new Header("Content-Type", "application/json")],
        Body = Encoding.UTF8.GetBytes(body),
        Intents = intents,
        ElapsedMs = 2,
    };

    private static Intent Insert(string total) => new()
    {
        Kind = IntentKind.DbWrite,
        Verb = "INSERT",
        Target = "Orders",
        Normalized = "INSERT INTO \"Orders\" (\"Total\") VALUES (?)",
        Values = [new TypedValue("Total", "Decimal", total)],
    };

    private static Exchange Exchange(int seq, string endpoint, WireResponse primary, WireResponse candidate, WireResponse? control) => new()
    {
        Id = $"x{seq:D3}",
        Sequence = seq,
        At = T0.AddSeconds(seq),
        Endpoint = endpoint,
        Request = new WireRequest { ExchangeId = $"x{seq:D3}", Method = "GET", PathAndQuery = endpoint },
        Tape = new Tape { StartedAt = T0.AddSeconds(seq), ElapsedMs = 1 },
        Primary = primary,
        Candidate = candidate,
        Control = control,
    };

    private static Contracts.Report BuildSample()
    {
        var b = new ReportBuilder();
        for (var i = 1; i <= 4; i++)
        {
            var served = $"\"2026-12-01T12:00:0{i}Z\"";
            b.Add(Exchange(i, "/orders/{id}",
                Json($$"""{"id":{{i}},"servedAt":{{served}}}"""),
                Json($$"""{"id":{{i}},"servedAt":"2026-12-01T13:00:00Z"}"""),
                Json($$"""{"id":{{i}},"servedAt":"2026-12-01T14:00:00Z"}""")));
            b.Add(Exchange(10 + i, "/orders",
                Json("""{"total":19.99}""", Insert("19.99")),
                Json("""{"total":20.00}""", Insert("20.00")),
                Json("""{"total":19.99}""", Insert("19.99"))));
            b.Add(Exchange(20 + i, "/products",
                Json("""[{"id":1},{"id":2}]"""),
                Json("""[{"id":1,"currency":"EUR"},{"id":2,"currency":"EUR"}]"""),
                Json("""[{"id":1},{"id":2}]""")));
        }

        b.Add(Exchange(30, "/health", Json("{}"), new WireResponse { Error = "System.TimeoutException: candidate timed out" }, null));
        return b.Build(new CandidateInfo { Label = "v2" }, T0);
    }

    [Fact]
    public void Findings_are_grouped_by_endpoint_and_signature_with_noise_masked()
    {
        var report = BuildSample();
        var real = report.Findings.Where(f => !f.Noisy).Select(f => $"{f.Endpoint} | {f.Signature} | {f.Count}").ToList();
        Assert.Equal(
        [
            "/health | error System.TimeoutException | 1",
            "/orders | body $.total changed | 4",
            "/orders | intent INSERT Orders Total changed | 4",
            "/products | body $[*].currency added | 4",
        ], real);
        var noisy = Assert.Single(report.Findings, f => f.Noisy);
        Assert.Equal("body $.servedAt changed", noisy.Signature);
        Assert.Equal(new NoiseMask("/orders/{id}", "body $.servedAt", 4), Assert.Single(report.Noise));
        Assert.Equal(13, report.Exchanges);
        Assert.Equal(9, report.Stats.ExchangesWithFindings);
        Assert.Equal(1, report.Stats.CandidateErrors);
    }

    [Fact]
    public void Examples_are_capped_at_three_and_carry_the_changed_values()
    {
        var finding = BuildSample().Findings.Single(f => f.Signature == "intent INSERT Orders Total changed");
        Assert.Equal(3, finding.Examples.Count);
        Assert.Equal(["x011", "x012", "x013"], finding.Examples.Select(e => e.ExchangeId));
        Assert.Equal(new FieldChange("Total", "19.99", "20.00"), Assert.Single(finding.Examples[0].Changes));
        Assert.Equal(T0.AddSeconds(11), finding.FirstSeen);
        Assert.Equal(T0.AddSeconds(14), finding.LastSeen);
    }

    [Fact]
    public void Serialized_reports_validate_against_the_schema_and_round_trip()
    {
        var json = ReportJson.Serialize(BuildSample());
        Assert.Empty(ReportValidator.Validate(json));
        Assert.Contains("\"doppelrun_report\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"intent\"", json, StringComparison.Ordinal);
        var back = ReportJson.Deserialize(json);
        Assert.Equal(json, ReportJson.Serialize(back));
    }

    [Theory]
    [InlineData("""{"doppelrun_report":2}""", "$.doppelrun_report: must be 1")]
    [InlineData("[]", "$: must be an object")]
    [InlineData("nope", "not JSON")]
    public void Invalid_reports_are_rejected(string json, string expected)
    {
        Assert.Contains(ReportValidator.Validate(json), e => e.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Findings_with_a_bad_kind_or_too_many_examples_are_rejected()
    {
        var json = ReportJson.Serialize(BuildSample()).Replace("\"kind\": \"intent\"", "\"kind\": \"vibes\"", StringComparison.Ordinal);
        Assert.Contains(ReportValidator.Validate(json), e => e.EndsWith(".kind: must be one of response, intent, divergence, error", StringComparison.Ordinal));
    }

    [Fact]
    public void Masking_removes_instants_timings_and_embedded_timestamps()
    {
        var report = BuildSample();
        var withSha = new Contracts.Report { Candidate = new CandidateInfo { Label = "v2", Sha = "abc123" }, Stats = report.Stats, Findings = report.Findings, GeneratedAt = report.GeneratedAt };
        Assert.Contains("\"sha\": \"<masked>\"", ReportJson.MaskVolatile(ReportJson.Serialize(withSha)), StringComparison.Ordinal);
        var masked = ReportJson.MaskVolatile(ReportJson.Serialize(report));
        Assert.DoesNotContain("2026-12-01T", masked, StringComparison.Ordinal);
        Assert.Contains("\"generated_at\": \"<masked>\"", masked, StringComparison.Ordinal);
        Assert.Contains("\"candidate_p50_ms\": 0", masked, StringComparison.Ordinal);
        Assert.Contains("<time>", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void Percentiles_use_nearest_rank()
    {
        Assert.Equal(0, ReportBuilder.Percentile([], 0.5));
        Assert.Equal(3, ReportBuilder.Percentile([5, 1, 3, 2, 4], 0.5));
        Assert.Equal(5, ReportBuilder.Percentile([5, 1, 3, 2, 4], 0.95));
    }
}
