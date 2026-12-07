using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Doppelrun.Core.Normalize;

/// <summary>Kind of a canonical JSON node.</summary>
public enum JsonKind
{
    /// <summary>null</summary>
    Null,

    /// <summary>true or false</summary>
    Boolean,

    /// <summary>A number, compared as a decimal.</summary>
    Number,

    /// <summary>A string.</summary>
    Text,

    /// <summary>An array.</summary>
    Array,

    /// <summary>An object with ordinally sorted keys.</summary>
    Map,
}

/// <summary>
/// An immutable JSON value in canonical form: object keys sorted ordinally (last duplicate wins),
/// numbers held as decimals with trailing zeros removed, strings unescaped.
/// </summary>
public sealed class CanonicalNode : IEquatable<CanonicalNode>
{
    private static readonly JsonSerializerOptions StringWriter = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private string? _text;

    private CanonicalNode(JsonKind kind) => Kind = kind;

    /// <summary>The JSON null value.</summary>
    public static CanonicalNode Null { get; } = new(JsonKind.Null);

    /// <summary>The kind of value.</summary>
    public JsonKind Kind { get; }

    /// <summary>Boolean value, for <see cref="JsonKind.Boolean"/>.</summary>
    public bool Boolean { get; private init; }

    /// <summary>Canonical number text, for <see cref="JsonKind.Number"/>.</summary>
    public string? Number { get; private init; }

    /// <summary>String value, for <see cref="JsonKind.Text"/>.</summary>
    public string? Text { get; private init; }

    /// <summary>Items, for <see cref="JsonKind.Array"/>.</summary>
    public IReadOnlyList<CanonicalNode> Items { get; private init; } = [];

    /// <summary>Properties sorted by ordinal key, for <see cref="JsonKind.Map"/>.</summary>
    public IReadOnlyList<KeyValuePair<string, CanonicalNode>> Properties { get; private init; } = [];

    /// <summary>Creates a boolean node.</summary>
    public static CanonicalNode FromBoolean(bool value) => new(JsonKind.Boolean) { Boolean = value };

    /// <summary>Creates a number node from JSON number text.</summary>
    public static CanonicalNode FromNumberText(string raw) => new(JsonKind.Number) { Number = CanonicalJson.CanonicalNumber(raw) };

    /// <summary>Creates a string node.</summary>
    public static CanonicalNode FromString(string value) => new(JsonKind.Text) { Text = value };

    /// <summary>Creates an array node.</summary>
    public static CanonicalNode FromItems(IReadOnlyList<CanonicalNode> items) => new(JsonKind.Array) { Items = items };

    /// <summary>Creates an object node; keys are sorted ordinally and the last duplicate wins.</summary>
    public static CanonicalNode FromProperties(IEnumerable<KeyValuePair<string, CanonicalNode>> properties)
    {
        var map = new SortedDictionary<string, CanonicalNode>(StringComparer.Ordinal);
        foreach (var (k, v) in properties)
        {
            map[k] = v;
        }

        return new(JsonKind.Map) { Properties = [.. map] };
    }

    /// <summary>Compact canonical JSON text of this node.</summary>
    public override string ToString()
    {
        if (_text is null)
        {
            var sb = new StringBuilder();
            Write(sb);
            _text = sb.ToString();
        }

        return _text;
    }

    /// <inheritdoc />
    public bool Equals(CanonicalNode? other) => other is not null && string.Equals(ToString(), other.ToString(), StringComparison.Ordinal);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is CanonicalNode n && Equals(n);

    /// <inheritdoc />
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());

    private void Write(StringBuilder sb)
    {
        switch (Kind)
        {
            case JsonKind.Null:
                sb.Append("null");
                break;
            case JsonKind.Boolean:
                sb.Append(Boolean ? "true" : "false");
                break;
            case JsonKind.Number:
                sb.Append(Number);
                break;
            case JsonKind.Text:
                sb.Append(JsonSerializer.Serialize(Text, StringWriter));
                break;
            case JsonKind.Array:
                sb.Append('[');
                for (var i = 0; i < Items.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }

                    Items[i].Write(sb);
                }

                sb.Append(']');
                break;
            case JsonKind.Map:
                sb.Append('{');
                for (var i = 0; i < Properties.Count; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }

                    sb.Append(JsonSerializer.Serialize(Properties[i].Key, StringWriter)).Append(':');
                    Properties[i].Value.Write(sb);
                }

                sb.Append('}');
                break;
            default:
                throw new InvalidOperationException($"unknown kind {Kind}");
        }
    }
}

/// <summary>Parses JSON into <see cref="CanonicalNode"/> trees.</summary>
public static class CanonicalJson
{
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 256 };

    /// <summary>Parses UTF-8 JSON. Throws <see cref="JsonException"/> when it is not valid JSON.</summary>
    public static CanonicalNode Parse(ReadOnlyMemory<byte> utf8)
    {
        using var doc = JsonDocument.Parse(utf8, Options);
        return From(doc.RootElement);
    }

    /// <summary>Parses JSON text. Throws <see cref="JsonException"/> when it is not valid JSON.</summary>
    public static CanonicalNode Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, Options);
        return From(doc.RootElement);
    }

    /// <summary>Parses UTF-8 JSON, returning <c>null</c> when it is empty or not valid JSON.</summary>
    public static CanonicalNode? TryParse(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.IsEmpty)
        {
            return null;
        }

        try
        {
            return Parse(utf8);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Returns the canonical text of a JSON document.</summary>
    public static string Canonicalize(string json) => Parse(json).ToString();

    /// <summary>Converts a <see cref="JsonElement"/> to its canonical form.</summary>
    public static CanonicalNode From(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => CanonicalNode.Null,
        JsonValueKind.True => CanonicalNode.FromBoolean(true),
        JsonValueKind.False => CanonicalNode.FromBoolean(false),
        JsonValueKind.Number => CanonicalNode.FromNumberText(e.GetRawText()),
        JsonValueKind.String => CanonicalNode.FromString(e.GetString() ?? string.Empty),
        JsonValueKind.Array => CanonicalNode.FromItems([.. e.EnumerateArray().Select(From)]),
        JsonValueKind.Object => CanonicalNode.FromProperties(e.EnumerateObject().Select(p => KeyValuePair.Create(p.Name, From(p.Value)))),
        _ => throw new JsonException($"unsupported JSON value kind {e.ValueKind}"),
    };

    /// <summary>
    /// Canonical text of a JSON number: compared as a decimal, so <c>1</c>, <c>1.0</c> and <c>1e0</c> are equal.
    /// Numbers outside the decimal range fall back to the shortest round-trip double text.
    /// </summary>
    public static string CanonicalNumber(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            return DecimalText(d);
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && double.IsFinite(f)
            ? f.ToString("R", CultureInfo.InvariantCulture)
            : raw.ToUpperInvariant();
    }

    /// <summary>Invariant text of a decimal without trailing fractional zeros; negative zero is <c>0</c>.</summary>
    public static string DecimalText(decimal d)
    {
        var s = d.ToString(CultureInfo.InvariantCulture);
        if (s.Contains('.', StringComparison.Ordinal))
        {
            s = s.TrimEnd('0').TrimEnd('.');
        }

        return s is "-0" or "" ? "0" : s;
    }
}
