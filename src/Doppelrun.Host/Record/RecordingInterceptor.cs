using System.Data.Common;
using Doppelrun.Contracts;
using Doppelrun.Core.Data;
using Doppelrun.Core.Match;
using Doppelrun.Core.Normalize;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Doppelrun.Host.Record;

/// <summary>
/// Added to every EF Core context of the primary. For sampled requests it materialises each result set into the tape
/// and hands EF a fresh reader over the copied rows, so the primary observes exactly the rows that were recorded.
/// Writes are recorded as intents too.
/// </summary>
internal sealed class RecordingInterceptor : DbCommandInterceptor
{
    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        var tape = TapeBuilder.Current;
        if (tape is null || tape.Overflowed)
        {
            return result;
        }

        var sequence = tape.NextSequence();
        var (sets, rows, affected) = TapeCapture.ReadAll(result);
        Record(tape, command, IoKind.DbReader, sequence, sets, rows, affected, scalar: null);
        return new TapeDataReader(sets, affected);
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        var tape = TapeBuilder.Current;
        if (tape is null || tape.Overflowed)
        {
            return result;
        }

        var sequence = tape.NextSequence();
        var (sets, rows, affected) = await TapeCapture.ReadAllAsync(result, cancellationToken).ConfigureAwait(false);
        Record(tape, command, IoKind.DbReader, sequence, sets, rows, affected, scalar: null);
        return new TapeDataReader(sets, affected);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        if (TapeBuilder.Current is { Overflowed: false } tape)
        {
            Record(tape, command, IoKind.DbScalar, tape.NextSequence(), [], 0, 0, result);
        }

        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        object? result,
        CancellationToken cancellationToken = default)
    {
        if (TapeBuilder.Current is { Overflowed: false } tape)
        {
            Record(tape, command, IoKind.DbScalar, tape.NextSequence(), [], 0, 0, result);
        }

        return new ValueTask<object?>(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        if (TapeBuilder.Current is { Overflowed: false } tape)
        {
            Record(tape, command, IoKind.DbNonQuery, tape.NextSequence(), [], 0, result, scalar: null);
        }

        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        if (TapeBuilder.Current is { Overflowed: false } tape)
        {
            Record(tape, command, IoKind.DbNonQuery, tape.NextSequence(), [], 0, result, scalar: null);
        }

        return new ValueTask<int>(result);
    }

    private static void Record(
        TapeBuilder tape,
        DbCommand command,
        IoKind kind,
        int sequence,
        List<TapeResultSet> sets,
        int rows,
        int affected,
        object? scalar)
    {
        if (!tape.TryAddRows(rows))
        {
            return;
        }

        var parameters = TapeCapture.Parameters(command);
        var record = new IoRecord
        {
            Key = IoKeys.Db(kind, command.CommandText, parameters),
            RawText = command.CommandText,
            Sequence = sequence,
            Parameters = parameters,
            ResultSets = sets,
            Scalar = scalar is DBNull ? null : scalar,
            RecordsAffected = affected,
        };
        tape.Add(record, SqlNormalizer.Intents(command.CommandText, parameters));
    }
}
