using System.Data;
using System.Data.Common;
using Doppelrun.Contracts;
using Doppelrun.Core.Data;
using Doppelrun.Core.Match;
using Doppelrun.Core.Normalize;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Doppelrun.Twin;

/// <summary>
/// Added to every EF Core context of the candidate. No command reaches a database: reads are answered from the tape,
/// writes are suppressed and recorded as intents, and transactions are no-ops.
/// </summary>
internal sealed class ReplayInterceptor : DbCommandInterceptor
{
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result) =>
        InterceptionResult<DbDataReader>.SuppressWithResult(Reader(command));

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult<DbDataReader>.SuppressWithResult(Reader(command)));

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result) =>
        InterceptionResult<object>.SuppressWithResult(Scalar(command)!);

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult<object>.SuppressWithResult(Scalar(command)!));

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result) =>
        InterceptionResult<int>.SuppressWithResult(NonQuery(command));

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult<int>.SuppressWithResult(NonQuery(command)));

    private static DbDataReader Reader(DbCommand command)
    {
        var (session, match, isWrite) = Replay(command, IoKind.DbReader);
        if (match?.Record is { } record)
        {
            return ReplayReader.From(record);
        }

        return ReplayReader.Empty(isWrite && session is not null ? 1 : 0);
    }

    private static object? Scalar(DbCommand command)
    {
        var (_, match, _) = Replay(command, IoKind.DbScalar);
        return match?.Record?.Scalar ?? DBNull.Value;
    }

    private static int NonQuery(DbCommand command)
    {
        var (_, match, isWrite) = Replay(command, IoKind.DbNonQuery);
        return match?.Record?.RecordsAffected ?? (isWrite ? 1 : 0);
    }

    private static (ReplaySession? Session, MatchResult? Match, bool IsWrite) Replay(DbCommand command, IoKind kind)
    {
        var sql = command.CommandText;
        var parameters = TapeCapture.Parameters(command);
        var statements = SqlNormalizer.Parse(sql);
        var isWrite = statements.Any(s => s.IsWrite);
        var session = ReplaySession.Current;
        if (session is null)
        {
            return (null, null, isWrite);
        }

        if (isWrite)
        {
            session.AddIntents(SqlNormalizer.Intents(sql, parameters));
        }

        var key = IoKeys.Db(kind, sql, parameters);
        var match = session.Matcher.Match(key, parameters);
        var call = $"{key.Kind} {key.Verb} {key.Target}";
        if (match.Kind == MatchKind.Unrecorded && (!isWrite || kind == IoKind.DbReader))
        {
            session.Diverge("unrecorded", call);
        }
        else if (match.Kind == MatchKind.BodyMismatch && !isWrite)
        {
            session.Diverge("body_mismatch", call, match.Fields);
        }

        return (session, match, isWrite);
    }
}

/// <summary>Keeps every candidate connection closed: opening is suppressed, so EF proceeds without a database.</summary>
internal sealed class ReplayConnectionInterceptor : DbConnectionInterceptor
{
    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
        InterceptionResult.Suppress();

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection,
        ConnectionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult.Suppress());

    public override InterceptionResult ConnectionClosing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
        InterceptionResult.Suppress();

    public override ValueTask<InterceptionResult> ConnectionClosingAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
        new(InterceptionResult.Suppress());
}

/// <summary>Makes transactions no-ops: a stand-in transaction is returned and commit or rollback do nothing.</summary>
internal sealed class ReplayTransactionInterceptor : DbTransactionInterceptor
{
    public override InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result) =>
        InterceptionResult<DbTransaction>.SuppressWithResult(new ReplayTransaction(connection, eventData.IsolationLevel));

    public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection,
        TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult<DbTransaction>.SuppressWithResult(new ReplayTransaction(connection, eventData.IsolationLevel)));

    public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) =>
        InterceptionResult.Suppress();

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult.Suppress());

    public override InterceptionResult TransactionRollingBack(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) =>
        InterceptionResult.Suppress();

    public override ValueTask<InterceptionResult> TransactionRollingBackAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult.Suppress());

    public override InterceptionResult CreatingSavepoint(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) =>
        InterceptionResult.Suppress();

    public override ValueTask<InterceptionResult> CreatingSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult.Suppress());

    public override InterceptionResult ReleasingSavepoint(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) =>
        InterceptionResult.Suppress();

    public override ValueTask<InterceptionResult> ReleasingSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult.Suppress());

    public override InterceptionResult RollingBackToSavepoint(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result) =>
        InterceptionResult.Suppress();

    public override ValueTask<InterceptionResult> RollingBackToSavepointAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default) =>
        new(InterceptionResult.Suppress());

    private sealed class ReplayTransaction(DbConnection connection, IsolationLevel isolation) : DbTransaction
    {
        public override IsolationLevel IsolationLevel => isolation;

        protected override DbConnection DbConnection => connection;

        public override void Commit()
        {
        }

        public override void Rollback()
        {
        }
    }
}
