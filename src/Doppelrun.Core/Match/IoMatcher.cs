using System.Text;
using Doppelrun.Contracts;
using Doppelrun.Core.Diff;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Match;

/// <summary>How a candidate call matched the primary's recording.</summary>
public enum MatchKind
{
    /// <summary>Same key, including the body: the recorded answer applies exactly.</summary>
    Exact,

    /// <summary>Same call shape, different body or parameters: the recorded answer is used and the difference reported.</summary>
    BodyMismatch,

    /// <summary>The primary made no such call.</summary>
    Unrecorded,
}

/// <summary>Result of matching one candidate call.</summary>
/// <param name="Kind">How it matched.</param>
/// <param name="Record">The primary's recorded call, unless <see cref="MatchKind.Unrecorded"/>.</param>
/// <param name="Fields">Differing fields, for <see cref="MatchKind.BodyMismatch"/>.</param>
public sealed record MatchResult(MatchKind Kind, IoRecord? Record, IReadOnlyList<FieldChange> Fields);

/// <summary>
/// Answers candidate I/O calls from the primary's recording of the same request, in order of occurrence:
/// first the earliest unconsumed call with the same key, then the earliest with the same shape. Thread-safe.
/// </summary>
public sealed class IoMatcher
{
    private readonly List<IoRecord> _records;
    private readonly bool[] _used;
    private readonly Lock _gate = new();

    /// <summary>Creates a matcher over the recorded calls of one request.</summary>
    public IoMatcher(IEnumerable<IoRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = records.OrderBy(r => r.Sequence).ToList();
        _used = new bool[_records.Count];
    }

    /// <summary>Matches a candidate call and consumes the recorded call it matched.</summary>
    /// <param name="key">The candidate call's key.</param>
    /// <param name="parameters">The candidate's database parameters, to name differing fields.</param>
    /// <param name="body">The candidate's HTTP request body, to name differing fields.</param>
    public MatchResult Match(IoKey key, IReadOnlyList<TypedValue>? parameters = null, ReadOnlyMemory<byte> body = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            for (var i = 0; i < _records.Count; i++)
            {
                if (!_used[i] && _records[i].Key == key)
                {
                    _used[i] = true;
                    return new MatchResult(MatchKind.Exact, _records[i], []);
                }
            }

            for (var i = 0; i < _records.Count; i++)
            {
                if (!_used[i] && _records[i].Key.Shape == key.Shape)
                {
                    _used[i] = true;
                    var record = _records[i];
                    var fields = key.Kind == IoKind.Http
                        ? BodyFields(record.RequestBody, body)
                        : IntentAligner.CompareValues(record.Parameters, parameters?.ToList() ?? []);
                    return new MatchResult(MatchKind.BodyMismatch, record, fields);
                }
            }

            return new MatchResult(MatchKind.Unrecorded, null, []);
        }
    }

    /// <summary>Recorded calls the candidate never made.</summary>
    public IReadOnlyList<IoRecord> Skipped()
    {
        lock (_gate)
        {
            return _records.Where((_, i) => !_used[i]).ToList();
        }
    }

    private static List<FieldChange> BodyFields(ReadOnlyMemory<byte> primary, ReadOnlyMemory<byte> candidate)
    {
        var a = CanonicalJson.TryParse(primary);
        var b = CanonicalJson.TryParse(candidate);
        if (a is not null && b is not null)
        {
            return JsonDiff.Compare(a, b).Select(d => new FieldChange(d.Path, d.Primary, d.Candidate)).ToList();
        }

        return [new FieldChange("body", Encoding.UTF8.GetString(primary.Span), Encoding.UTF8.GetString(candidate.Span))];
    }
}
