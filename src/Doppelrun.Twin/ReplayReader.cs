using System.Data.Common;
using Doppelrun.Contracts;
using Doppelrun.Core.Data;

namespace Doppelrun.Twin;

/// <summary>Readers handed to EF Core in place of real database results.</summary>
internal static class ReplayReader
{
    /// <summary>A reader over a recorded call's result sets.</summary>
    public static DbDataReader From(IoRecord record) => new TapeDataReader(record.ResultSets, record.RecordsAffected);

    /// <summary>A reader with one empty result set.</summary>
    public static DbDataReader Empty(int recordsAffected = 0) => new TapeDataReader([new TapeResultSet()], recordsAffected);
}
