using System.Data.Common;
using Doppelrun.Contracts;
using Doppelrun.Core.Normalize;

namespace Doppelrun.Core.Data;

/// <summary>Copies database readers and parameters into tape form.</summary>
public static class TapeCapture
{
    /// <summary>Reads every result set of <paramref name="reader"/> into memory, then disposes it.</summary>
    /// <param name="reader">The provider's reader.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    /// <returns>The result sets, the total number of rows and the provider's records-affected count.</returns>
    public static async Task<(List<TapeResultSet> Sets, int Rows, int RecordsAffected)> ReadAllAsync(DbDataReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var sets = new List<TapeResultSet>();
        var rows = 0;
        var affected = 0;
        await using (reader.ConfigureAwait(false))
        {
            do
            {
                var set = new TapeResultSet { Columns = Columns(reader) };
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    set.Rows.Add(RowOf(reader));
                    rows++;
                }

                sets.Add(set);
            }
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
            affected = reader.RecordsAffected;
        }

        return (sets, rows, affected);
    }

    /// <summary>Synchronous form of <see cref="ReadAllAsync"/>.</summary>
    public static (List<TapeResultSet> Sets, int Rows, int RecordsAffected) ReadAll(DbDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var sets = new List<TapeResultSet>();
        var rows = 0;
        var affected = 0;
        using (reader)
        {
            do
            {
                var set = new TapeResultSet { Columns = Columns(reader) };
                while (reader.Read())
                {
                    set.Rows.Add(RowOf(reader));
                    rows++;
                }

                sets.Add(set);
            }
            while (reader.NextResult());
            affected = reader.RecordsAffected;
        }

        return (sets, rows, affected);
    }

    /// <summary>The parameters of a command as typed strings, in order.</summary>
    public static List<TypedValue> Parameters(DbCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var list = new List<TypedValue>(command.Parameters.Count);
        var ordinal = 0;
        foreach (DbParameter p in command.Parameters)
        {
            // Unnamed (positional) parameters are named by ordinal so that each one stays distinguishable in diffs.
            list.Add(Values.Typed(string.IsNullOrEmpty(p.ParameterName) ? "?" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) : p.ParameterName, p.Value));
            ordinal++;
        }

        return list;
    }

    private static List<TapeColumn> Columns(DbDataReader reader)
    {
        var columns = new List<TapeColumn>(reader.FieldCount);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns.Add(new TapeColumn(reader.GetName(i), reader.GetFieldType(i).FullName ?? "System.Object", reader.GetDataTypeName(i)));
        }

        return columns;
    }

    private static object?[] RowOf(DbDataReader reader)
    {
        var row = new object?[reader.FieldCount];
        for (var i = 0; i < row.Length; i++)
        {
            row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        }

        return row;
    }
}
