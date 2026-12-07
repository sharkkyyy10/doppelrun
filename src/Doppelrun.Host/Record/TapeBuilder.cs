using Doppelrun.Contracts;

namespace Doppelrun.Host.Record;

/// <summary>
/// Collects the I/O of one sampled request into a <see cref="Tape"/>. The current builder flows with the request
/// through an <see cref="AsyncLocal{T}"/>; when a request is not sampled it is <c>null</c> and recorders pass through.
/// </summary>
internal sealed class TapeBuilder
{
    private static readonly AsyncLocal<TapeBuilder?> CurrentBuilder = new();
    private readonly Lock _gate = new();
    private readonly List<IoRecord> _records = [];
    private readonly List<Intent> _intents = [];
    private readonly int _maxRows;
    private int _sequence = -1;
    private int _rows;
    private bool _sealed;

    public TapeBuilder(DateTimeOffset startedAt, int maxRows, int maxBodyBytes)
    {
        StartedAt = startedAt;
        _maxRows = maxRows;
        MaxBodyBytes = maxBodyBytes;
    }

    /// <summary>The builder of the request being served, or <c>null</c>.</summary>
    public static TapeBuilder? Current
    {
        get => CurrentBuilder.Value;
        set => CurrentBuilder.Value = value;
    }

    public DateTimeOffset StartedAt { get; }

    public int MaxBodyBytes { get; }

    /// <summary>True once a cap was exceeded; the request is then not mirrored.</summary>
    public bool Overflowed { get; private set; }

    public int NextSequence() => Interlocked.Increment(ref _sequence);

    public void MarkOverflow() => Overflowed = true;

    /// <summary>Counts <paramref name="rows"/> against the per-request cap; returns false (and overflows) when it is exceeded.</summary>
    public bool TryAddRows(int rows)
    {
        lock (_gate)
        {
            _rows += rows;
            if (_rows > _maxRows)
            {
                Overflowed = true;
            }

            return !Overflowed;
        }
    }

    public void Add(IoRecord record, IEnumerable<Intent> intents)
    {
        lock (_gate)
        {
            if (_sealed || Overflowed)
            {
                return;
            }

            _records.Add(record);
            foreach (var intent in intents)
            {
                _intents.Add(new Intent
                {
                    Kind = intent.Kind,
                    Verb = intent.Verb,
                    Target = intent.Target,
                    Normalized = intent.Normalized,
                    Values = intent.Values,
                    Sequence = _intents.Count,
                });
            }
        }
    }

    /// <summary>Freezes the builder: later I/O (for example from fire-and-forget work) is ignored.</summary>
    public Tape Build(double elapsedMs)
    {
        lock (_gate)
        {
            _sealed = true;
            return new Tape
            {
                StartedAt = StartedAt,
                ElapsedMs = elapsedMs,
                Records = [.. _records.OrderBy(r => r.Sequence)],
                Intents = [.. _intents],
                RowCount = _rows,
                Overflowed = Overflowed,
            };
        }
    }
}
