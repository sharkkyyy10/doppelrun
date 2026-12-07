namespace Doppelrun.Contracts;

/// <summary>One mirrored request: what the primary received, recorded and answered, and what the twins answered.</summary>
public sealed class Exchange
{
    /// <summary>Unique identifier.</summary>
    public required string Id { get; init; }

    /// <summary>Capture order in the primary, from one. Reports sort exchanges by it, so output is deterministic.</summary>
    public long Sequence { get; init; }

    /// <summary>When the primary started serving the request.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>Route pattern of the endpoint (for example <c>/orders/{id}</c>), or the path when unknown.</summary>
    public required string Endpoint { get; init; }

    /// <summary>The request.</summary>
    public required WireRequest Request { get; init; }

    /// <summary>The primary's recorded I/O.</summary>
    public required Tape Tape { get; init; }

    /// <summary>The primary's response and intents.</summary>
    public required WireResponse Primary { get; init; }

    /// <summary>The candidate's response, intents and divergences.</summary>
    public WireResponse? Candidate { get; set; }

    /// <summary>The control twin's response (the primary's own build replayed), used as the noise baseline.</summary>
    public WireResponse? Control { get; set; }
}
