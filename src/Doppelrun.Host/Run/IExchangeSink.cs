using Doppelrun.Contracts;

namespace Doppelrun.Host.Run;

/// <summary>Receives recorded exchanges from the middleware.</summary>
internal interface IExchangeSink
{
    /// <summary>True when exchanges are wanted (a candidate is loaded, the breaker is closed and the budget allows it).</summary>
    bool IsAccepting { get; }

    /// <summary>Hands an exchange over without blocking.</summary>
    void Enqueue(Exchange exchange);
}
