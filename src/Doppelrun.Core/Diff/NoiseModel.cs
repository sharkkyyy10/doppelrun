using Doppelrun.Contracts;

namespace Doppelrun.Core.Diff;

/// <summary>
/// Learns which fields are noise from the control twin (the primary's own build replayed on the same exchange),
/// after Diffy: a field on which primary and control disagree in at least <c>threshold</c> exchanges of an endpoint is masked.
/// </summary>
public sealed class NoiseModel
{
    private readonly int _threshold;
    private readonly Dictionary<(string Endpoint, string Path), int> _counts = [];

    /// <summary>Creates a model that masks a path once it has been observed in <paramref name="threshold"/> exchanges.</summary>
    public NoiseModel(int threshold = 3)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threshold, 1);
        _threshold = threshold;
    }

    /// <summary>Records the noise keys on which primary and control disagreed in one exchange.</summary>
    public void Observe(string endpoint, IEnumerable<string> noiseKeys)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(noiseKeys);
        foreach (var key in noiseKeys.Distinct(StringComparer.Ordinal))
        {
            _counts[(endpoint, key)] = _counts.GetValueOrDefault((endpoint, key)) + 1;
        }
    }

    /// <summary>True when <paramref name="noiseKey"/> is masked for <paramref name="endpoint"/>.</summary>
    public bool IsNoisy(string endpoint, string noiseKey) => _counts.GetValueOrDefault((endpoint, noiseKey)) >= _threshold;

    /// <summary>All masked paths, sorted.</summary>
    public IReadOnlyList<NoiseMask> Masks() => _counts
        .Where(kv => kv.Value >= _threshold)
        .Select(kv => new NoiseMask(kv.Key.Endpoint, kv.Key.Path, kv.Value))
        .OrderBy(m => m.Endpoint, StringComparer.Ordinal)
        .ThenBy(m => m.Path, StringComparer.Ordinal)
        .ToList();

    /// <summary>Noise key of a response difference: part and path pattern, without the change kind.</summary>
    public static string Key(ResponseDifference d)
    {
        ArgumentNullException.ThrowIfNull(d);
        return $"{d.Part.ToString().ToLowerInvariant()} {JsonDifference.ToPattern(d.Path)}";
    }

    /// <summary>Noise key of a changed intent field.</summary>
    public static string Key(Intent intent, string field)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return $"intent {intent.Verb} {intent.Target}.{field}";
    }
}
