using System.Collections;
using System.Data.Common;
using System.Globalization;
using Doppelrun.Contracts;

namespace Doppelrun.Core.Data;

/// <summary>
/// A <see cref="DbDataReader"/> over recorded result sets. Values are stored as the provider returned them and converted
/// on read, the way ADO.NET providers do (an <see cref="long"/> read with <see cref="GetInt32"/>, a decimal stored as text, …).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1010", Justification = "DbDataReader defines the non-generic enumeration contract.")]
public sealed class TapeDataReader : DbDataReader
{
    private readonly IList<TapeResultSet> _sets;
    private readonly int _recordsAffected;
    private int _set;
    private int _row = -1;
    private bool _closed;

    /// <summary>Creates a reader positioned before the first row of the first result set.</summary>
    public TapeDataReader(IList<TapeResultSet> resultSets, int recordsAffected)
    {
        ArgumentNullException.ThrowIfNull(resultSets);
        _sets = resultSets;
        _recordsAffected = recordsAffected;
    }

    private TapeResultSet Current => _set < _sets.Count ? _sets[_set] : new TapeResultSet();

    private object?[] Row => _row >= 0 && _row < Current.Rows.Count
        ? Current.Rows[_row]
        : throw new InvalidOperationException("No current row.");

    /// <inheritdoc />
    public override int FieldCount => Current.Columns.Count;

    /// <inheritdoc />
    public override bool HasRows => Current.Rows.Count > 0;

    /// <inheritdoc />
    public override bool IsClosed => _closed;

    /// <inheritdoc />
    public override int RecordsAffected => _recordsAffected;

    /// <inheritdoc />
    public override int Depth => 0;

    /// <inheritdoc />
    public override object this[int ordinal] => GetValue(ordinal);

    /// <inheritdoc />
    public override object this[string name] => GetValue(GetOrdinal(name));

    /// <inheritdoc />
    public override bool Read() => ++_row < Current.Rows.Count;

    /// <inheritdoc />
    public override bool NextResult()
    {
        _set++;
        _row = -1;
        return _set < _sets.Count;
    }

    /// <inheritdoc />
    public override Task<bool> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Read());

    /// <inheritdoc />
    public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => Task.FromResult(NextResult());

    /// <inheritdoc />
    public override void Close() => _closed = true;

    /// <inheritdoc />
    public override string GetName(int ordinal) => Current.Columns[ordinal].Name;

    /// <inheritdoc />
    public override int GetOrdinal(string name)
    {
        for (var i = 0; i < Current.Columns.Count; i++)
        {
            if (string.Equals(Current.Columns[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        for (var i = 0; i < Current.Columns.Count; i++)
        {
            if (string.Equals(Current.Columns[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(name), name, "No such column.");
    }

    /// <inheritdoc />
    public override string GetDataTypeName(int ordinal) => Current.Columns[ordinal].DataTypeName;

    /// <inheritdoc />
    public override Type GetFieldType(int ordinal) => Type.GetType(Current.Columns[ordinal].ClrType) ?? typeof(object);

    /// <inheritdoc />
    public override object GetValue(int ordinal) => Row[ordinal] ?? DBNull.Value;

    /// <inheritdoc />
    public override int GetValues(object[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var n = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < n; i++)
        {
            values[i] = GetValue(i);
        }

        return n;
    }

    /// <inheritdoc />
    public override bool IsDBNull(int ordinal) => Row[ordinal] is null or DBNull;

    /// <inheritdoc />
    public override bool GetBoolean(int ordinal) => Raw(ordinal) switch
    {
        bool b => b,
        string s => s is "1" || bool.Parse(s),
        var v => Convert.ToInt64(v, CultureInfo.InvariantCulture) != 0,
    };

    /// <inheritdoc />
    public override byte GetByte(int ordinal) => Convert.ToByte(Raw(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override char GetChar(int ordinal) => Raw(ordinal) is string s ? s[0] : Convert.ToChar(Raw(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override short GetInt16(int ordinal) => Convert.ToInt16(Raw(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override int GetInt32(int ordinal) => Convert.ToInt32(Raw(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override long GetInt64(int ordinal) => Convert.ToInt64(Raw(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override float GetFloat(int ordinal) => Convert.ToSingle(Raw(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override double GetDouble(int ordinal) => Convert.ToDouble(Raw(ordinal), CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override decimal GetDecimal(int ordinal) => Raw(ordinal) switch
    {
        string s => decimal.Parse(s, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture),
        var v => Convert.ToDecimal(v, CultureInfo.InvariantCulture),
    };

    /// <inheritdoc />
    public override string GetString(int ordinal) => Raw(ordinal) switch
    {
        string s => s,
        byte[] b => System.Text.Encoding.UTF8.GetString(b),
        var v => Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <inheritdoc />
    public override DateTime GetDateTime(int ordinal) => Raw(ordinal) switch
    {
        DateTime d => d,
        DateTimeOffset o => o.DateTime,
        string s => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        double julian => DateTime.FromOADate(julian - 2415018.5),
        var v => new DateTime(Convert.ToInt64(v, CultureInfo.InvariantCulture), DateTimeKind.Unspecified),
    };

    /// <inheritdoc />
    public override Guid GetGuid(int ordinal) => Raw(ordinal) switch
    {
        Guid g => g,
        byte[] b => new Guid(b),
        var v => Guid.Parse(Convert.ToString(v, CultureInfo.InvariantCulture)!),
    };

    /// <inheritdoc />
    public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length)
    {
        var data = Raw(ordinal) as byte[] ?? System.Text.Encoding.UTF8.GetBytes(GetString(ordinal));
        if (buffer is null)
        {
            return data.Length;
        }

        var n = (int)Math.Max(0, Math.Min(length, data.Length - dataOffset));
        Array.Copy(data, dataOffset, buffer, bufferOffset, n);
        return n;
    }

    /// <inheritdoc />
    public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length)
    {
        var data = GetString(ordinal);
        if (buffer is null)
        {
            return data.Length;
        }

        var n = (int)Math.Max(0, Math.Min(length, data.Length - dataOffset));
        data.CopyTo((int)dataOffset, buffer, bufferOffset, n);
        return n;
    }

    /// <inheritdoc />
    public override Stream GetStream(int ordinal) => new MemoryStream(Raw(ordinal) as byte[] ?? System.Text.Encoding.UTF8.GetBytes(GetString(ordinal)), false);

    /// <inheritdoc />
    public override TextReader GetTextReader(int ordinal) => new StringReader(GetString(ordinal));

    /// <inheritdoc />
    public override T GetFieldValue<T>(int ordinal)
    {
        var t = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (IsDBNull(ordinal))
        {
            return default(T) is null ? default! : throw new InvalidCastException($"Column {ordinal} is null.");
        }

        object value = t switch
        {
            _ when t == typeof(bool) => GetBoolean(ordinal),
            _ when t == typeof(byte) => GetByte(ordinal),
            _ when t == typeof(short) => GetInt16(ordinal),
            _ when t == typeof(int) => GetInt32(ordinal),
            _ when t == typeof(long) => GetInt64(ordinal),
            _ when t == typeof(float) => GetFloat(ordinal),
            _ when t == typeof(double) => GetDouble(ordinal),
            _ when t == typeof(decimal) => GetDecimal(ordinal),
            _ when t == typeof(string) => GetString(ordinal),
            _ when t == typeof(DateTime) => GetDateTime(ordinal),
            _ when t == typeof(DateTimeOffset) => Raw(ordinal) is DateTimeOffset o ? o : DateTimeOffset.Parse(GetString(ordinal), CultureInfo.InvariantCulture),
            _ when t == typeof(DateOnly) => Raw(ordinal) is DateOnly d ? d : DateOnly.FromDateTime(GetDateTime(ordinal)),
            _ when t == typeof(TimeOnly) => Raw(ordinal) is TimeOnly o ? o : TimeOnly.Parse(GetString(ordinal), CultureInfo.InvariantCulture),
            _ when t == typeof(TimeSpan) => Raw(ordinal) is TimeSpan s ? s : TimeSpan.Parse(GetString(ordinal), CultureInfo.InvariantCulture),
            _ when t == typeof(Guid) => GetGuid(ordinal),
            _ when t == typeof(byte[]) => Raw(ordinal) as byte[] ?? System.Text.Encoding.UTF8.GetBytes(GetString(ordinal)),
            _ when t == typeof(char) => GetChar(ordinal),
            _ when t.IsEnum => Enum.ToObject(t, GetInt64(ordinal)),
            _ => Raw(ordinal),
        };
        return (T)value;
    }

    /// <inheritdoc />
    public override IEnumerator GetEnumerator() => new DbEnumerator(this, closeReader: false);

    private object Raw(int ordinal) => Row[ordinal] is { } v and not DBNull ? v : throw new InvalidCastException($"Column {ordinal} is null.");
}
