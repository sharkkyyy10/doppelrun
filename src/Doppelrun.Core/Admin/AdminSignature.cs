using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Doppelrun.Core.Admin;

/// <summary>
/// Request signing for the admin endpoints: <c>X-Doppelrun-Signature: sha256=&lt;hex&gt;</c>, an HMAC-SHA256 over
/// <c>method + "\n" + path + "\n" + sha256(body) + "\n" + timestamp</c>, with <c>X-Doppelrun-Timestamp</c> in Unix seconds.
/// </summary>
public static class AdminSignature
{
    /// <summary>Signature header.</summary>
    public const string SignatureHeader = "X-Doppelrun-Signature";

    /// <summary>Timestamp header.</summary>
    public const string TimestampHeader = "X-Doppelrun-Timestamp";

    /// <summary>Allowed clock skew.</summary>
    public static readonly TimeSpan MaxSkew = TimeSpan.FromSeconds(300);

    /// <summary>The string that is signed.</summary>
    public static string Canonical(string method, string pathAndQuery, string bodySha256Hex, long timestamp)
    {
        ArgumentNullException.ThrowIfNull(method);
        return string.Join('\n', method.ToUpperInvariant(), pathAndQuery, bodySha256Hex, timestamp.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The header value <c>sha256=&lt;hex&gt;</c> for a request.</summary>
    public static string Sign(string key, string method, string pathAndQuery, string bodySha256Hex, long timestamp)
    {
        ArgumentNullException.ThrowIfNull(key);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(Canonical(method, pathAndQuery, bodySha256Hex, timestamp)));
        return "sha256=" + Convert.ToHexStringLower(mac);
    }

    /// <summary>Constant-time comparison of two header values.</summary>
    public static bool Matches(string expected, string actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual));
    }
}
