namespace Doppelrun.Contracts;

/// <summary>Versioning of the report JSON written by Doppelrun (see docs/REPORT_SCHEMA.md).</summary>
public static class ReportSchema
{
    /// <summary>The value of the <c>doppelrun_report</c> field in every report this build writes.</summary>
    public const int Version = 1;
}
