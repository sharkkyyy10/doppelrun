namespace Doppelrun.Analyzers;

/// <summary>Identifiers of the Doppelrun analyzer rules.</summary>
public static class DiagnosticIds
{
    /// <summary>new HttpClient(...) outside dependency injection.</summary>
    public const string DirectHttpClient = "DR001";

    /// <summary>DbConnection.Open used directly.</summary>
    public const string DirectDbOpen = "DR002";

    /// <summary>Wall-clock time or random identifiers inside request handlers.</summary>
    public const string NonDeterminism = "DR003";

    /// <summary>A static mutable field in the application assembly.</summary>
    public const string StaticMutableState = "DR004";
}
