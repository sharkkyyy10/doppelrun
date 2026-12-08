using System.Globalization;
using Doppelrun.Core;
using Doppelrun.Core.Admin;
using Microsoft.AspNetCore.Http;

namespace Doppelrun.Host.Admin;

/// <summary>
/// Verifies admin requests: HMAC-SHA256 signature, timestamp within ±300 s, and no signature seen in the last 10 minutes.
/// </summary>
internal sealed class HmacAuth(string key, TimeProvider time)
{
    public static readonly TimeSpan NonceWindow = TimeSpan.FromMinutes(10);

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

    /// <summary>Verifies an HTTP request whose body has already been read.</summary>
    public string? Verify(HttpRequest request, ReadOnlySpan<byte> body) => Verify(
        request.Method,
        request.Path.Value + request.QueryString.Value,
        body,
        request.Headers[AdminSignature.SignatureHeader].ToString(),
        request.Headers[AdminSignature.TimestampHeader].ToString());
}
