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
