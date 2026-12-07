namespace Doppelrun.Contracts;

/// <summary>
/// The only entry point the host process uses to talk to a build loaded in another load context.
/// Implemented by <c>Doppelrun.Twin.CandidateHost</c> inside each candidate context.
/// </summary>
public interface ICandidate : IAsyncDisposable
{
    /// <summary>Serves <paramref name="request"/> with every I/O call answered from <paramref name="tape"/>.</summary>
    /// <param name="request">The recorded request.</param>
    /// <param name="tape">The primary's recording of the same request.</param>
    /// <param name="cancellationToken">Cancels the execution.</param>
    /// <returns>The build's response, its intents and its divergences.</returns>
    Task<WireResponse> HandleAsync(WireRequest request, Tape tape, CancellationToken cancellationToken);
}

/// <summary>How a candidate (or control) host is started inside its load context.</summary>
public sealed class CandidateSettings
{
    /// <summary>The candidate directory: content root of the hosted app.</summary>
    public required string ContentRoot { get; init; }

    /// <summary>Hosting environment name, the same as the primary's.</summary>
    public required string Environment { get; init; }

    /// <summary>Configuration values applied to the hosted app.</summary>
    public IDictionary<string, string?> Configuration { get; init; } = new Dictionary<string, string?>();

    /// <summary>Time allowed for the host to start.</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Registered as a service inside every candidate and control host. Doppelrun components that find it stay inert,
/// so a candidate that itself uses Doppelrun never mirrors or loads anything.
/// </summary>
public sealed class CandidateMarker;
