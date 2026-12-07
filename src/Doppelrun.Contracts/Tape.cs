namespace Doppelrun.Contracts;

/// <summary>Everything the primary did while serving one sampled request: its I/O, its writes and its timing.</summary>
public sealed class Tape
{
    /// <summary>The instant the primary started serving the request.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>How long the primary took, in milliseconds.</summary>
    public double ElapsedMs { get; set; }

    /// <summary>The I/O calls, in the order they were made.</summary>
    public IList<IoRecord> Records { get; init; } = [];

    /// <summary>The primary's own side effects, in order.</summary>
    public IList<Intent> Intents { get; init; } = [];

    /// <summary>Total rows materialised into the tape.</summary>
    public int RowCount { get; set; }

    /// <summary>True when a cap was exceeded; such a request is not mirrored.</summary>
    public bool Overflowed { get; set; }
}
