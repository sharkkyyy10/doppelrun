namespace Doppelrun.Contracts;

/// <summary>What kind of side effect an intent describes.</summary>
public enum IntentKind
{
    /// <summary>A database write (INSERT, UPDATE, DELETE or MERGE).</summary>
    DbWrite,

    /// <summary>An outgoing HTTP call.</summary>
    HttpCall,
}

/// <summary>A side effect a build made, or would have made: one database write statement or one outgoing HTTP call.</summary>
public sealed class Intent
{
    /// <summary>The kind of side effect.</summary>
    public required IntentKind Kind { get; init; }

    /// <summary>SQL verb or HTTP method.</summary>
    public required string Verb { get; init; }

    /// <summary>Table name, or the normalised URL.</summary>
    public required string Target { get; init; }

    /// <summary>Normalised statement text, or <c>METHOD url</c>.</summary>
    public required string Normalized { get; init; }

    /// <summary>Values written, by column (for SQL) or by JSON path (for HTTP bodies).</summary>
    public IList<TypedValue> Values { get; init; } = [];

    /// <summary>Position of the intent among all intents of the request, from zero.</summary>
    public int Sequence { get; init; }
}
