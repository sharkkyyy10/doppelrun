using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Match;

/// <summary>Builds <see cref="IoKey"/>s for HTTP calls and database commands, identically on both sides of the boundary.</summary>
public static class IoKeys
{
    /// <summary>Key of an outgoing HTTP request.</summary>
    public static IoKey Http(string method, Uri uri, ReadOnlySpan<byte> body)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(uri);
        return new IoKey(IoKind.Http, method.ToUpperInvariant(), UrlNormalizer.Normalize(uri), body.IsEmpty ? string.Empty : Hashing.Sha256Hex(body));
    }

    /// <summary>Key of a database command: verb and normalised SQL, plus a hash of the typed parameter values.</summary>
    public static IoKey Db(IoKind kind, string commandText, IReadOnlyList<TypedValue> parameters)
    {
        ArgumentNullException.ThrowIfNull(commandText);
        ArgumentNullException.ThrowIfNull(parameters);
        var statements = SqlNormalizer.Parse(commandText);
        var verb = statements.Count == 0 ? string.Empty : statements[0].Verb;
        var normalized = string.Join("; ", statements.Select(s => s.Text));
        return new IoKey(kind, verb, normalized, ParameterHash(parameters));
    }

    /// <summary>Hash of parameter names, types and values in order.</summary>
    public static string ParameterHash(IReadOnlyList<TypedValue> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var p in parameters)
        {
            sb.Append(p.Name).Append('=').Append(p.Type ?? "null").Append(':').Append(p.Value ?? "␀").Append('\n');
        }

        return Hashing.Sha256Hex(sb.ToString());
    }
}
