namespace Doppelrun.Contracts;

/// <summary>The kind of I/O call recorded on a tape.</summary>
public enum IoKind
{
    /// <summary>An outgoing HTTP request made through <c>IHttpClientFactory</c>.</summary>
    Http,

    /// <summary>A database command executed as a reader (queries, and writes that return rows).</summary>
    DbReader,

    /// <summary>A database command executed as a scalar.</summary>
    DbScalar,

    /// <summary>A database command executed as a non-query.</summary>
    DbNonQuery,
}

/// <summary>
/// Matching key of an I/O call: kind, method or verb, normalised target and body hash.
/// Two calls with the same key are the same call; the same key without the body hash is the same call shape.
/// </summary>
/// <param name="Kind">The kind of call.</param>
/// <param name="Verb">HTTP method, or the SQL verb (SELECT, INSERT, …).</param>
/// <param name="Target">Normalised URL, or normalised SQL text.</param>
/// <param name="BodyHash">SHA-256 of the request body, or of the typed parameter values.</param>
public sealed record IoKey(IoKind Kind, string Verb, string Target, string BodyHash)
{
    /// <summary>The key without its body hash: identifies the shape of a call.</summary>
    public string Shape => $"{Kind}|{Verb}|{Target}";

    /// <inheritdoc />
    public override string ToString() => $"{Kind} {Verb} {Target} #{(BodyHash.Length > 12 ? BodyHash[..12] : BodyHash)}";
}
