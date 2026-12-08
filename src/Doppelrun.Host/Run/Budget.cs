namespace Doppelrun.Host.Run;

/// <summary>
/// Pauses mirroring when the managed heap has grown more than <see cref="DoppelrunOptions.MemoryBudgetMb"/> above the
/// baseline measured at startup.
/// </summary>
internal sealed class Budget
{
    private readonly Func<long> _heapBytes;
    private readonly long _budgetBytes;

    public Budget(DoppelrunOptions options, Func<long>? heapBytes = null)
    {
        _heapBytes = heapBytes ?? (() => GC.GetGCMemoryInfo().HeapSizeBytes);
        _budgetBytes = options.MemoryBudgetMb * 1024L * 1024L;
        BaselineBytes = _heapBytes();
    }

    public long BaselineBytes { get; }

    public long GrowthBytes => Math.Max(0, _heapBytes() - BaselineBytes);

    public bool WithinBudget => GrowthBytes <= _budgetBytes;
}
