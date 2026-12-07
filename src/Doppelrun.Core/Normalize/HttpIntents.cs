using Doppelrun.Contracts;

namespace Doppelrun.Core.Normalize;

/// <summary>Builds the intent of an outgoing HTTP call, identically on both sides of the boundary.</summary>
public static class HttpIntents
{
    /// <summary>Most body leaves kept as intent values.</summary>
    public const int MaxLeaves = 64;

    /// <summary>
    /// Intent of <c>method uri</c> with <paramref name="body"/>: JSON bodies contribute one value per leaf path;
    /// other bodies contribute their SHA-256.
    /// </summary>
    public static Intent Create(string method, Uri uri, ReadOnlyMemory<byte> body, int sequence)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(uri);
        var url = UrlNormalizer.Normalize(uri);
        var verb = method.ToUpperInvariant();
        var values = new List<TypedValue>();
        if (!body.IsEmpty)
        {
            if (CanonicalJson.TryParse(body) is { } json)
            {
                Leaves("$", json, values);
            }
            else
            {
                values.Add(new TypedValue("body", "sha256", Hashing.Sha256Hex(body.Span)));
            }
        }

        return new Intent
        {
            Kind = IntentKind.HttpCall,
            Verb = verb,
            Target = url,
            Normalized = $"{verb} {url}",
            Values = values,
            Sequence = sequence,
        };
    }

    private static void Leaves(string path, CanonicalNode node, List<TypedValue> into)
    {
        if (into.Count >= MaxLeaves)
        {
            return;
        }

        switch (node.Kind)
        {
            case JsonKind.Map when node.Properties.Count > 0:
                foreach (var (k, v) in node.Properties)
                {
                    Leaves(Diff.JsonDiff.Member(path, k), v, into);
                }

                break;
            case JsonKind.Array when node.Items.Count > 0:
                for (var i = 0; i < node.Items.Count; i++)
                {
                    Leaves($"{path}[{i}]", node.Items[i], into);
                }

                break;
            default:
                into.Add(new TypedValue(path, "json", node.ToString()));
                break;
        }
    }
}
