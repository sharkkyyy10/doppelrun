namespace Doppelrun.Contracts;

/// <summary>A candidate could not be started.</summary>
public sealed class CandidateLoadException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reason">Machine-readable reason.</param>
    /// <param name="message">Human-readable detail.</param>
    /// <param name="inner">The cause. Callers in the host process must not keep it: it may belong to the candidate context.</param>
    public CandidateLoadException(string reason, string message, Exception? inner = null)
        : base(message, inner) => Reason = reason;

    /// <summary>Creates the exception.</summary>
    public CandidateLoadException()
        : this("startup_failed", "the candidate could not be started")
    {
    }

    /// <summary>Creates the exception.</summary>
    public CandidateLoadException(string message)
        : this("startup_failed", message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public CandidateLoadException(string message, Exception inner)
        : this("startup_failed", message, inner)
    {
    }

    /// <summary>Machine-readable reason: <c>no_host</c>, <c>startup_timeout</c>, <c>startup_failed</c>, <c>not_publish_output</c>, <c>twin_version_mismatch</c>, <c>unsafe</c> or <c>blocked_by_leak</c>.</summary>
    public string Reason { get; }
}
