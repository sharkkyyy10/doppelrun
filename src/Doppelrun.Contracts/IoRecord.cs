namespace Doppelrun.Contracts;

/// <summary>A named header value.</summary>
/// <param name="Name">Header name.</param>
/// <param name="Value">Header value.</param>
public sealed record Header(string Name, string Value);

/// <summary>A database command parameter as a typed string, so values can be compared and shown.</summary>
/// <param name="Name">Parameter name as written in the command (for example <c>@p0</c>).</param>
/// <param name="Type">CLR type name of the value, or <c>null</c> for a database null.</param>
/// <param name="Value">The value formatted with the invariant culture, or <c>null</c>.</param>
public sealed record TypedValue(string Name, string? Type, string? Value);

/// <summary>A column of a recorded result set.</summary>
/// <param name="Name">Column name.</param>
/// <param name="ClrType">Full name of the CLR field type reported by the provider.</param>
/// <param name="DataTypeName">Provider data type name.</param>
public sealed record TapeColumn(string Name, string ClrType, string DataTypeName);

/// <summary>One materialised result set of a database reader.</summary>
public sealed class TapeResultSet
{
    /// <summary>The columns, in order.</summary>
    public IList<TapeColumn> Columns { get; init; } = [];

    /// <summary>The rows. Values are primitives (<see cref="long"/>, <see cref="double"/>, <see cref="string"/>, byte arrays …) or <c>null</c>.</summary>
    public IList<object?[]> Rows { get; init; } = [];
}

/// <summary>One I/O call the primary made while serving a request, with the answer it received.</summary>
public sealed class IoRecord
{
    /// <summary>Matching key of the call.</summary>
    public required IoKey Key { get; init; }

    /// <summary>The raw command text or URL, before normalisation.</summary>
    public required string RawText { get; init; }

    /// <summary>Position of the call among all calls of the request, from zero.</summary>
    public int Sequence { get; init; }

    /// <summary>Database command parameters as typed strings.</summary>
    public IList<TypedValue> Parameters { get; init; } = [];

    /// <summary>HTTP request body, if any.</summary>
    public ReadOnlyMemory<byte> RequestBody { get; init; }

    /// <summary>HTTP response status.</summary>
    public int Status { get; init; }

    /// <summary>HTTP response headers.</summary>
    public IList<Header> ResponseHeaders { get; init; } = [];

    /// <summary>HTTP response body.</summary>
    public ReadOnlyMemory<byte> ResponseBody { get; init; }

    /// <summary>Result sets returned by a database reader.</summary>
    public IList<TapeResultSet> ResultSets { get; init; } = [];

    /// <summary>Value returned by a scalar command.</summary>
    public object? Scalar { get; init; }

    /// <summary>Rows affected, as reported by the provider.</summary>
    public int RecordsAffected { get; init; }
}
