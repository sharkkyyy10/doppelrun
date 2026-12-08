using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Doppelrun.Core.Report;

/// <summary>Reads and writes report JSON (snake_case, enums as snake_case strings, indented).</summary>
public static partial class ReportJson
{
    private static readonly HashSet<string> VolatileKeys = new(StringComparer.Ordinal) { "generated_at", "first_seen", "last_seen", "sha" };

    /// <summary>Serializer options for report JSON.</summary>
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        IndentSize = 2,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    /// <summary>Serializes a report.</summary>
    public static string Serialize(Contracts.Report report) => JsonSerializer.Serialize(report, Options) + "\n";

    /// <summary>Deserializes a report; throws <see cref="JsonException"/> when the JSON does not match.</summary>
    public static Contracts.Report Deserialize(string json) =>
        JsonSerializer.Deserialize<Contracts.Report>(json, Options) ?? throw new JsonException("empty report");

    /// <summary>
    /// Masks everything that differs between two runs of the same traffic: generation and first/last-seen instants, the
    /// upload hash (it depends on the build machine),
    /// timing statistics (<c>*_ms</c>) and ISO-8601 timestamps inside strings. Used to check that a committed report is reproducible.
    /// </summary>
    public static string MaskVolatile(string json)
    {
        var node = JsonNode.Parse(json) ?? throw new JsonException("empty report");
        return Mask(node, key: null)?.ToJsonString(Options) + "\n";
    }

    private static JsonNode? Mask(JsonNode? node, string? key)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var name in o.Select(kv => kv.Key).ToList())
                {
                    o[name] = Mask(o[name]?.DeepClone(), name);
                }

                return o;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    a[i] = Mask(a[i]?.DeepClone(), null);
                }

                return a;
            case JsonValue v when key is not null && VolatileKeys.Contains(key):
                return JsonValue.Create("<masked>");
            case JsonValue v when key is not null && key.EndsWith("_ms", StringComparison.Ordinal):
                return JsonValue.Create(0);
            case JsonValue v when v.TryGetValue<string>(out var s):
                return JsonValue.Create(Timestamp().Replace(s, "<time>"));
            default:
                return node;
        }
    }

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})?")]
    private static partial Regex Timestamp();
}
