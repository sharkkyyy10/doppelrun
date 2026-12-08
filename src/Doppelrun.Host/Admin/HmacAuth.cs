using System.Globalization;
using Doppelrun.Core;
using Doppelrun.Core.Admin;
using Microsoft.AspNetCore.Http;

namespace Doppelrun.Host.Admin;

/// <summary>
/// Verifies admin requests: HMAC-SHA256 signature, timestamp within ±300 s, and no signature seen within the accepted window.
/// </summary>
internal sealed class HmacAuth(string key, TimeProvider time)
{
    // A timestamp is accepted for up to 2 × MaxSkew (plus a second of truncation either side), so a signature must be
    // remembered at least that long or it could be replayed at the edge of the window.
    public static readonly TimeSpan NonceWindow = (2 * AdminSignature.MaxSkew) + TimeSpan.FromSeconds(2);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    /// <summary>Returns <c>null</c> when the request is authentic, otherwise the reason it is not.</summary>
    public string? Verify(string method, string pathAndQuery, ReadOnlySpan<byte> body, string? signature, string? timestamp)
    {
        if (string.IsNullOrEmpty(signature) || string.IsNullOrEmpty(timestamp))
        {
            return "missing signature or timestamp";
        }

        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return "bad timestamp";
        }

        var now = time.GetUtcNow();
        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > AdminSignature.MaxSkew.TotalSeconds)
        {
            return "stale timestamp";
        }

        var expected = AdminSignature.Sign(key, method, pathAndQuery, Hashing.Sha256Hex(body), seconds);
        if (!AdminSignature.Matches(expected, signature))
        {
            return "bad signature";
        }

        lock (_gate)
        {
            foreach (var old in _seen.Where(kv => now - kv.Value > NonceWindow).Select(kv => kv.Key).ToList())
            {
                _seen.Remove(old);
            }

            if (!_seen.TryAdd(signature, now))
            {
                return "replayed request";
            }
        }

        return null;
    }

    /// <summary>
    /// Checks what can be checked before reading the body: both headers present, a numeric timestamp within the skew.
    /// Returns <c>null</c> when the request may proceed to full verification.
    /// </summary>
    public string? PreCheck(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var signature = request.Headers[AdminSignature.SignatureHeader].ToString();
        var timestamp = request.Headers[AdminSignature.TimestampHeader].ToString();
        if (signature.Length == 0 || timestamp.Length == 0)
        {
            return "missing signature or timestamp";
        }

        if (!signature.StartsWith("sha256=", StringComparison.Ordinal) || signature.Length != 71)
        {
            return "bad signature";
        }

        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return "bad timestamp";
        }

        return Math.Abs(time.GetUtcNow().ToUnixTimeSeconds() - seconds) > AdminSignature.MaxSkew.TotalSeconds ? "stale timestamp" : null;
    }

    /// <summary>Verifies an HTTP request whose body has already been read.</summary>
    public string? Verify(HttpRequest request, ReadOnlySpan<byte> body) => Verify(
        request.Method,
        request.Path.Value + request.QueryString.Value,
        body,
        request.Headers[AdminSignature.SignatureHeader].ToString(),
        request.Headers[AdminSignature.TimestampHeader].ToString());
}
