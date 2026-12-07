namespace Doppelrun.Contracts;

/// <summary>Where a finding was observed.</summary>
public enum FindingKind
{
    /// <summary>A difference in status, headers or body.</summary>
    Response,

    /// <summary>A write or outgoing call that was added, removed or changed.</summary>
    Intent,

    /// <summary>An I/O call of the candidate that the tape could not answer exactly.</summary>
    Divergence,

    /// <summary>The candidate threw or timed out.</summary>
    Error,
}

/// <summary>One difference between the primary and the candidate, grouped across exchanges by endpoint and signature.</summary>
public sealed class Finding
{
    /// <summary>Endpoint route pattern.</summary>
    public required string Endpoint { get; init; }

    /// <summary>Where the difference was observed.</summary>
    public required FindingKind Kind { get; init; }

    /// <summary>Stable description used for grouping, for example <c>body $[*].currency added</c>.</summary>
    public required string Signature { get; init; }

    /// <summary>True when the control twin shows the same difference, so it is noise rather than a regression.</summary>
    public bool Noisy { get; set; }

    /// <summary>Number of exchanges that showed this difference.</summary>
    public int Count { get; set; }

    /// <summary>First exchange instant.</summary>
    public DateTimeOffset FirstSeen { get; set; }

    /// <summary>Last exchange instant.</summary>
    public DateTimeOffset LastSeen { get; set; }

    /// <summary>Up to three example exchanges.</summary>
    public IList<FindingExample> Examples { get; init; } = [];
}

/// <summary>A concrete occurrence of a finding.</summary>
public sealed class FindingExample
{
    /// <summary>Exchange identifier.</summary>
    public required string ExchangeId { get; init; }

    /// <summary>Request line, for example <c>POST /orders</c>.</summary>
    public required string Request { get; init; }

    /// <summary>The changed values in this exchange.</summary>
    public IList<FieldChange> Changes { get; init; } = [];

    /// <summary>Request body, truncated to 2 kB.</summary>
    public string? RequestBody { get; init; }

    /// <summary>Primary response body, truncated to 2 kB.</summary>
    public string? PrimaryBody { get; init; }

    /// <summary>Candidate response body, truncated to 2 kB.</summary>
    public string? CandidateBody { get; init; }
}
