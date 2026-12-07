using System.Text.Json;
using Doppelrun.Contracts;

namespace Doppelrun.Core.Report;

/// <summary>Validates report JSON against schema version 1 (docs/REPORT_SCHEMA.md).</summary>
public static class ReportValidator
{
    private static readonly string[] Kinds = ["response", "intent", "divergence", "error"];

    /// <summary>Returns the schema violations of <paramref name="json"/>; empty when it is a valid version 1 report.</summary>
    public static IReadOnlyList<string> Validate(string json)
    {
        var errors = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            Validate(doc.RootElement, errors);
        }
        catch (JsonException e)
        {
            errors.Add($"not JSON: {e.Message}");
        }

        return errors;
    }

    private static void Validate(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            errors.Add("$: must be an object");
            return;
        }

        if (!root.TryGetProperty("doppelrun_report", out var version) || version.ValueKind != JsonValueKind.Number
            || version.GetInt32() != ReportSchema.Version)
        {
            errors.Add($"$.doppelrun_report: must be {ReportSchema.Version}");
        }

        if (Require(root, "candidate", JsonValueKind.Object, "$", errors) is { } candidate)
        {
            Require(candidate, "label", JsonValueKind.String, "$.candidate", errors);
            Optional(candidate, "scan_findings", JsonValueKind.Array, "$.candidate", errors);
        }

        if (Require(root, "exchanges", JsonValueKind.Number, "$", errors) is { } n && n.GetInt32() < 0)
        {
            errors.Add("$.exchanges: must not be negative");
        }

        if (Require(root, "stats", JsonValueKind.Object, "$", errors) is { } stats)
        {
            foreach (var f in new[] { "candidate_errors", "exchanges_with_findings", "candidate_p50_ms", "candidate_p95_ms", "primary_p50_ms" })
            {
                Require(stats, f, JsonValueKind.Number, "$.stats", errors);
            }
        }

        if (Require(root, "findings", JsonValueKind.Array, "$", errors) is { } findings)
        {
            var i = 0;
            foreach (var f in findings.EnumerateArray())
            {
                ValidateFinding(f, $"$.findings[{i++}]", errors);
            }
        }

        if (Require(root, "endpoints", JsonValueKind.Array, "$", errors) is { } endpoints)
        {
            var i = 0;
            foreach (var e in endpoints.EnumerateArray())
            {
                var path = $"$.endpoints[{i++}]";
                Require(e, "endpoint", JsonValueKind.String, path, errors);
                Require(e, "exchanges", JsonValueKind.Number, path, errors);
                Require(e, "findings", JsonValueKind.Number, path, errors);
            }
        }

        if (Require(root, "noise", JsonValueKind.Array, "$", errors) is { } noise)
        {
            var i = 0;
            foreach (var m in noise.EnumerateArray())
            {
                var path = $"$.noise[{i++}]";
                Require(m, "endpoint", JsonValueKind.String, path, errors);
                Require(m, "path", JsonValueKind.String, path, errors);
                Require(m, "observations", JsonValueKind.Number, path, errors);
            }
        }
    }

    private static void ValidateFinding(JsonElement f, string path, List<string> errors)
    {
        Require(f, "endpoint", JsonValueKind.String, path, errors);
        Require(f, "signature", JsonValueKind.String, path, errors);
        if (Require(f, "kind", JsonValueKind.String, path, errors) is { } kind && !Kinds.Contains(kind.GetString()))
        {
            errors.Add($"{path}.kind: must be one of {string.Join(", ", Kinds)}");
        }

        if (!f.TryGetProperty("noisy", out var noisy) || noisy.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors.Add($"{path}.noisy: required boolean");
        }

        if (Require(f, "count", JsonValueKind.Number, path, errors) is { } count && count.GetInt32() < 1)
        {
            errors.Add($"{path}.count: must be at least 1");
        }

        if (Require(f, "examples", JsonValueKind.Array, path, errors) is { } examples)
        {
            if (examples.GetArrayLength() > 3)
            {
                errors.Add($"{path}.examples: at most 3");
            }

            var i = 0;
            foreach (var x in examples.EnumerateArray())
            {
                var xp = $"{path}.examples[{i++}]";
                Require(x, "exchange_id", JsonValueKind.String, xp, errors);
                Require(x, "request", JsonValueKind.String, xp, errors);
                if (Require(x, "changes", JsonValueKind.Array, xp, errors) is { } changes)
                {
                    foreach (var c in changes.EnumerateArray())
                    {
                        Require(c, "field", JsonValueKind.String, xp + ".changes[]", errors);
                    }
                }
            }
        }
    }

    private static JsonElement? Require(JsonElement obj, string name, JsonValueKind kind, string path, List<string> errors)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == kind)
        {
            return value;
        }

        errors.Add($"{path}.{name}: required {kind.ToString().ToLowerInvariant()}");
        return null;
    }

    private static void Optional(JsonElement obj, string name, JsonValueKind kind, string path, List<string> errors)
    {
        if (obj.TryGetProperty(name, out var value) && value.ValueKind != kind)
        {
            errors.Add($"{path}.{name}: must be {kind.ToString().ToLowerInvariant()}");
        }
    }
}
