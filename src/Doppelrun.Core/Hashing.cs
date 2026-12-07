using System.Security.Cryptography;

namespace Doppelrun.Core;

/// <summary>Stable content hashes used for I/O keys and report signatures.</summary>
public static class Hashing
{
    /// <summary>Lower-case hex SHA-256 of <paramref name="data"/>.</summary>
    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    /// <summary>Lower-case hex SHA-256 of the UTF-8 bytes of <paramref name="text"/>.</summary>
    public static string Sha256Hex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Sha256Hex(System.Text.Encoding.UTF8.GetBytes(text));
    }
}
