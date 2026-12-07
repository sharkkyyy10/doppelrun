using System.Collections.Concurrent;
using Doppelrun.Contracts;
using Doppelrun.Core.Match;
using Microsoft.Extensions.Time.Testing;

namespace Doppelrun.Twin;

/// <summary>
/// State of one replayed request inside the candidate: the primary's tape, the matcher answering I/O from it,
/// the frozen clock, and what the candidate did (intents, divergences, logs).
/// </summary>
internal sealed class ReplaySession
{
    /// <summary>Header that carries the session id from the host's call into the candidate's pipeline.</summary>
    public const string Header = "X-Doppelrun-Replay";
    public const int MaxLogLines = 200;

    private static readonly AsyncLocal<ReplaySession?> CurrentSession = new();
    private static readonly ConcurrentDictionary<string, ReplaySession> ActiveSessions = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly List<Intent> _intents = [];
    private readonly List<Divergence> _divergences = [];
    private readonly List<string> _logs = [];

    public ReplaySession(Tape tape)
    {
        Id = Guid.NewGuid().ToString("N");
        Tape = tape;
        Matcher = new IoMatcher(tape.Records);
        Time = new FakeTimeProvider(tape.StartedAt);
    }

    public static ReplaySession? Current
    {
        get => CurrentSession.Value;
        set => CurrentSession.Value = value;
    }

    public string Id { get; }

    public Tape Tape { get; }

    public IoMatcher Matcher { get; }

    public FakeTimeProvider Time { get; }

    public static void Register(ReplaySession session) => ActiveSessions[session.Id] = session;

    public static void Unregister(ReplaySession session) => ActiveSessions.TryRemove(session.Id, out _);

    public static ReplaySession? Find(string id) => ActiveSessions.TryGetValue(id, out var s) ? s : null;

    public void AddIntents(IEnumerable<Intent> intents)
    {
        lock (_gate)
        {
            foreach (var i in intents)
            {
                _intents.Add(new Intent
                {
                    Kind = i.Kind,
                    Verb = i.Verb,
                    Target = i.Target,
                    Normalized = i.Normalized,
                    Values = i.Values,
                    Sequence = _intents.Count,
                });
            }
        }
    }

    public void Diverge(string kind, string call, IEnumerable<FieldChange>? fields = null)
    {
        lock (_gate)
        {
            _divergences.Add(new Divergence { Kind = kind, Call = call, Fields = fields?.ToList() ?? [] });
        }
    }

    public void Log(string line)
    {
        lock (_gate)
        {
            if (_logs.Count < MaxLogLines)
            {
                _logs.Add(line);
            }
        }
    }

    /// <summary>Copies what the candidate did into <paramref name="response"/>, adding calls it skipped.</summary>
    public void CopyTo(WireResponse response)
    {
        lock (_gate)
        {
            foreach (var i in _intents)
            {
                response.Intents.Add(i);
            }

            foreach (var d in _divergences)
            {
                response.Divergences.Add(d);
            }

            foreach (var skipped in Matcher.Skipped())
            {
                response.Divergences.Add(new Divergence { Kind = "skipped", Call = $"{skipped.Key.Kind} {skipped.Key.Verb} {skipped.Key.Target}" });
            }

            foreach (var l in _logs)
            {
                response.Logs.Add(l);
            }
        }
    }
}
