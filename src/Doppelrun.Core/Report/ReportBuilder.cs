using Doppelrun.Contracts;
using Doppelrun.Core.Diff;

namespace Doppelrun.Core.Report;

/// <summary>Settings of the report builder.</summary>
public sealed class ReportOptions
{
    /// <summary>Endpoints whose JSON arrays are compared as multisets.</summary>
    public IReadOnlySet<string> UnorderedArrayEndpoints { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Response headers that take part in diffs; <c>null</c> for the default allow-list.</summary>
    public IReadOnlySet<string>? HeaderAllowList { get; init; }

    /// <summary>Exchanges in which primary and control must disagree on a path before it is masked as noise.</summary>
    public int NoiseThreshold { get; init; } = 3;

    /// <summary>Example exchanges kept per finding.</summary>
    public int ExamplesPerFinding { get; init; } = 3;

    /// <summary>Body previews in examples are truncated to this many characters.</summary>
    public int BodyPreviewChars { get; init; } = 2048;
}

/// <summary>Accumulates compared exchanges and builds the <see cref="Contracts.Report"/>. Thread-safe.</summary>
public sealed class ReportBuilder
{
    private const int MaxChangesPerExample = 20;
    private readonly ReportOptions _options;
    private readonly List<Exchange> _exchanges = [];
    private readonly Lock _gate = new();

    /// <summary>Creates a builder.</summary>
    public ReportBuilder(ReportOptions? options = null) => _options = options ?? new ReportOptions();

    /// <summary>Exchanges added so far.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _exchanges.Count;
            }
        }
    }

    /// <summary>Adds a compared exchange (its <see cref="Exchange.Candidate"/> must be set).</summary>
    public void Add(Exchange exchange)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        lock (_gate)
        {
            _exchanges.Add(exchange);
        }
    }

    /// <summary>Builds the report over exchanges at or after <paramref name="since"/>.</summary>
    public Contracts.Report Build(CandidateInfo candidate, DateTimeOffset? generatedAt = null, DateTimeOffset? since = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        List<Exchange> exchanges;
        lock (_gate)
        {
            exchanges = _exchanges
                .Where(e => e.Candidate is not null && (since is null || e.At >= since))
                .OrderBy(e => e.Sequence)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .ToList();
        }

        var noise = new NoiseModel(_options.NoiseThreshold);
        foreach (var e in exchanges.Where(e => e.Control is { Error: null }))
        {
            noise.Observe(e.Endpoint, NoiseKeys(e, e.Control!));
        }

        var groups = new Dictionary<(string, FindingKind, string), Group>();
        var withFindings = 0;
        foreach (var e in exchanges)
        {
            var hits = Observations(e).GroupBy(o => (o.Kind, o.Signature)).ToList();
            var anyReal = false;
            foreach (var hit in hits)
            {
                var noisy = hit.All(o => o.NoiseKey is not null && noise.IsNoisy(e.Endpoint, o.NoiseKey));
                anyReal |= !noisy;
                var key = (e.Endpoint, hit.Key.Kind, hit.Key.Signature);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = new Group(new Finding
                    {
                        Endpoint = e.Endpoint,
                        Kind = hit.Key.Kind,
                        Signature = hit.Key.Signature,
                        FirstSeen = e.At,
                    });
                    groups.Add(key, group);
                }

                group.Noisy &= noisy;
                group.Finding.Count++;
                group.Finding.LastSeen = e.At;
                if (group.Finding.Examples.Count < _options.ExamplesPerFinding)
                {
                    group.Finding.Examples.Add(Example(e, hit.SelectMany(o => o.Changes).Take(MaxChangesPerExample)));
                }
            }

            withFindings += anyReal ? 1 : 0;
        }

        foreach (var g in groups.Values)
        {
            g.Finding.Noisy = g.Noisy;
        }

        var findings = groups.Values.Select(g => g.Finding)
            .OrderBy(f => f.Endpoint, StringComparer.Ordinal)
            .ThenBy(f => f.Kind)
            .ThenBy(f => f.Signature, StringComparer.Ordinal)
            .ToList();
        var endpoints = exchanges.GroupBy(e => e.Endpoint, StringComparer.Ordinal)
            .Select(g => new EndpointSummary(g.Key, g.Count(), findings.Count(f => f.Endpoint == g.Key && !f.Noisy)))
            .OrderBy(s => s.Endpoint, StringComparer.Ordinal)
            .ToList();
        var candidateTimes = exchanges.Where(e => e.Candidate!.Error is null).Select(e => e.Candidate!.ElapsedMs).ToList();
        return new Contracts.Report
        {
            Candidate = candidate,
            GeneratedAt = generatedAt,
            Exchanges = exchanges.Count,
            Stats = new ReportStats
            {
                CandidateErrors = exchanges.Count(e => e.Candidate!.Error is not null),
                ExchangesWithFindings = withFindings,
                CandidateP50Ms = Percentile(candidateTimes, 0.50),
                CandidateP95Ms = Percentile(candidateTimes, 0.95),
                PrimaryP50Ms = Percentile(exchanges.Select(e => e.Tape.ElapsedMs).ToList(), 0.50),
            },
            Findings = findings,
            Endpoints = endpoints,
            Noise = [.. noise.Masks()],
        };
    }

    /// <summary>Nearest-rank percentile, rounded to 0.01; 0 for an empty list.</summary>
    public static double Percentile(IReadOnlyList<double> values, double p)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        var rank = (int)Math.Ceiling(p * sorted.Count);
        return Math.Round(sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)], 2);
    }

    private IEnumerable<string> NoiseKeys(Exchange e, WireResponse control)
    {
        var unordered = _options.UnorderedArrayEndpoints.Contains(e.Endpoint);
        foreach (var d in ResponseDiff.Compare(e.Primary, control, unordered, _options.HeaderAllowList))
        {
            yield return NoiseModel.Key(d);
        }

        foreach (var a in IntentAligner.Align(e.Primary.Intents.ToList(), control.Intents.ToList()))
        {
            if (a.Op == AlignOp.Changed)
            {
                foreach (var c in a.Changes)
                {
                    yield return NoiseModel.Key(a.Subject, c.Field);
                }
            }
            else if (a.Op != AlignOp.Same)
            {
                yield return $"intent {a.Subject.Verb} {a.Subject.Target}";
            }
        }
    }

    private IEnumerable<Observation> Observations(Exchange e)
    {
        var candidate = e.Candidate!;
        if (candidate.Error is not null)
        {
            var type = candidate.Error.Split(':', 2)[0].Trim();
            yield return new Observation(FindingKind.Error, $"error {type}", null, [new FieldChange("error", null, candidate.Error)]);
            yield break;
        }

        var unordered = _options.UnorderedArrayEndpoints.Contains(e.Endpoint);
        foreach (var d in ResponseDiff.Compare(e.Primary, candidate, unordered, _options.HeaderAllowList))
        {
            yield return new Observation(FindingKind.Response, d.Signature, NoiseModel.Key(d), [new FieldChange(d.Path, d.Primary, d.Candidate)]);
        }

        foreach (var a in IntentAligner.Align(e.Primary.Intents.ToList(), candidate.Intents.ToList()))
        {
            var subject = a.Subject;
            switch (a.Op)
            {
                case AlignOp.Changed:
                    foreach (var c in a.Changes)
                    {
                        yield return new Observation(
                            FindingKind.Intent,
                            $"intent {subject.Verb} {subject.Target} {c.Field} changed",
                            NoiseModel.Key(subject, c.Field),
                            [c]);
                    }

                    break;
                case AlignOp.Added:
                case AlignOp.Removed:
                    var added = a.Op == AlignOp.Added;
                    var changes = new List<FieldChange> { new("statement", added ? null : subject.Normalized, added ? subject.Normalized : null) };
                    changes.AddRange(subject.Values.Select(v => new FieldChange(v.Name, added ? null : v.Value, added ? v.Value : null)));
                    yield return new Observation(
                        FindingKind.Intent,
                        $"intent {subject.Verb} {subject.Target} {(added ? "added" : "removed")}",
                        $"intent {subject.Verb} {subject.Target}",
                        changes);
                    break;
                default:
                    break;
            }
        }

        foreach (var d in candidate.Divergences)
        {
            yield return new Observation(FindingKind.Divergence, $"divergence {d.Kind} {d.Call}", null, d.Fields.ToList());
        }
    }

    private FindingExample Example(Exchange e, IEnumerable<FieldChange> changes) => new()
    {
        ExchangeId = e.Id,
        Request = $"{e.Request.Method} {e.Request.PathAndQuery}",
        Changes = changes.ToList(),
        RequestBody = e.Request.Body.IsEmpty ? null : ResponseDiff.Preview(e.Request.Body, _options.BodyPreviewChars),
        PrimaryBody = ResponseDiff.Preview(e.Primary.Body, _options.BodyPreviewChars),
        CandidateBody = ResponseDiff.Preview(e.Candidate!.Body, _options.BodyPreviewChars),
    };

    private sealed record Observation(FindingKind Kind, string Signature, string? NoiseKey, IReadOnlyList<FieldChange> Changes);

    private sealed class Group(Finding finding)
    {
        public Finding Finding { get; } = finding;

        public bool Noisy { get; set; } = true;
    }
}
