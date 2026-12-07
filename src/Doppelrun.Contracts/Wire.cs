namespace Doppelrun.Contracts;

/// <summary>A request as it crosses the load-context boundary.</summary>
public sealed class WireRequest
{
    /// <summary>Identifier of the exchange this request belongs to.</summary>
    public required string ExchangeId { get; init; }

    /// <summary>HTTP method.</summary>
    public required string Method { get; init; }

    /// <summary>Path and query string.</summary>
    public required string PathAndQuery { get; init; }

    /// <summary>Request headers.</summary>
    public IList<Header> Headers { get; init; } = [];

    /// <summary>Request body.</summary>
    public ReadOnlyMemory<byte> Body { get; init; }
}

/// <summary>A response as it crosses the load-context boundary, with what the build did to produce it.</summary>
public sealed class WireResponse
{
    /// <summary>HTTP status, or 0 when the build failed before responding.</summary>
    public int Status { get; set; }

    /// <summary>Response headers.</summary>
    public IList<Header> Headers { get; init; } = [];

    /// <summary>Response body.</summary>
    public ReadOnlyMemory<byte> Body { get; set; }

    /// <summary>Side effects the build made (primary) or would have made (candidate).</summary>
    public IList<Intent> Intents { get; init; } = [];

    /// <summary>I/O calls that could not be answered from the tape, or did not match it exactly.</summary>
    public IList<Divergence> Divergences { get; init; } = [];

    /// <summary>Log lines written while handling the request (at most 200).</summary>
    public IList<string> Logs { get; init; } = [];

    /// <summary>Time spent handling the request, in milliseconds.</summary>
    public double ElapsedMs { get; set; }

    /// <summary>Error message when the build threw or timed out.</summary>
    public string? Error { get; set; }
}

/// <summary>An I/O call of the candidate that did not line up with the primary's recording.</summary>
public sealed class Divergence
{
    /// <summary>One of <c>unrecorded</c>, <c>body_mismatch</c> or <c>skipped</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>The call, as <c>Kind Verb Target</c>.</summary>
    public required string Call { get; init; }

    /// <summary>Fields that differ, for <c>body_mismatch</c>.</summary>
    public IList<FieldChange> Fields { get; init; } = [];
}

/// <summary>A field whose value differs between primary and candidate.</summary>
/// <param name="Field">Column, parameter or JSON path.</param>
/// <param name="Primary">The primary's value, or <c>null</c> when absent.</param>
/// <param name="Candidate">The candidate's value, or <c>null</c> when absent.</param>
public sealed record FieldChange(string Field, string? Primary, string? Candidate);
