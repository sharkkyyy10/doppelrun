namespace Doppelrun.Contracts;

/// <summary>The report written by Doppelrun (schema in docs/REPORT_SCHEMA.md).</summary>
public sealed class Report
{
    /// <summary>Schema version; always <see cref="ReportSchema.Version"/>.</summary>
    public int DoppelrunReport { get; init; } = ReportSchema.Version;

    /// <summary>The candidate the report is about.</summary>
    public required CandidateInfo Candidate { get; init; }

    /// <summary>Report generation instant, or <c>null</c> when masked for reproducible output.</summary>
    public DateTimeOffset? GeneratedAt { get; init; }

    /// <summary>Exchanges compared.</summary>
    public int Exchanges { get; init; }

    /// <summary>Exchange counts and timings.</summary>
    public required ReportStats Stats { get; init; }

    /// <summary>Findings, sorted by endpoint, kind and signature.</summary>
    public IList<Finding> Findings { get; init; } = [];

    /// <summary>Endpoints compared, with exchange and finding counts.</summary>
    public IList<EndpointSummary> Endpoints { get; init; } = [];

    /// <summary>Paths masked as noise, by endpoint.</summary>
    public IList<NoiseMask> Noise { get; init; } = [];
}

/// <summary>Identity and safety state of a candidate.</summary>
public sealed class CandidateInfo
{
    /// <summary>Human label from doppelrun.json.</summary>
    public required string Label { get; init; }

    /// <summary>Content hash of the uploaded build.</summary>
    public string? Sha { get; init; }

    /// <summary>Result of the IL safety scan.</summary>
    public IList<string> ScanFindings { get; init; } = [];

    /// <summary>True when the candidate was loaded although the scan found I/O that bypasses dependency injection.</summary>
    public bool IsolationNotGuaranteed { get; init; }
}

/// <summary>Counts and timings over the exchanges of a report.</summary>
public sealed class ReportStats
{
    /// <summary>Exchanges where the candidate threw or timed out.</summary>
    public int CandidateErrors { get; init; }

    /// <summary>Exchanges with at least one non-noise finding.</summary>
    public int ExchangesWithFindings { get; init; }

    /// <summary>Median candidate time in milliseconds.</summary>
    public double CandidateP50Ms { get; init; }

    /// <summary>95th-percentile candidate time in milliseconds.</summary>
    public double CandidateP95Ms { get; init; }

    /// <summary>Median primary time in milliseconds.</summary>
    public double PrimaryP50Ms { get; init; }
}

/// <summary>Per-endpoint totals.</summary>
/// <param name="Endpoint">Route pattern.</param>
/// <param name="Exchanges">Exchanges seen.</param>
/// <param name="Findings">Non-noise findings.</param>
public sealed record EndpointSummary(string Endpoint, int Exchanges, int Findings);

/// <summary>A field masked as noise for one endpoint.</summary>
/// <param name="Endpoint">Route pattern.</param>
/// <param name="Path">JSON path pattern or intent field.</param>
/// <param name="Observations">Exchanges in which the control twin differed from the primary on this path.</param>
public sealed record NoiseMask(string Endpoint, string Path, int Observations);
