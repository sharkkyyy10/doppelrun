using Doppelrun.Contracts;
using Doppelrun.Core.Report;
using Doppelrun.Host.Candidate;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Doppelrun.Host.Run;

/// <summary>Load state of the candidate slot.</summary>
public enum LoadState
{
    /// <summary>No candidate has been pushed.</summary>
    None,

    /// <summary>A candidate is being loaded.</summary>
    Loading,

    /// <summary>A candidate is loaded and mirroring.</summary>
    Loaded,

    /// <summary>The last push failed to load.</summary>
    LoadFailed,

    /// <summary>A previous candidate leaked on unload; loads are refused until the process restarts.</summary>
    Blocked,
}

/// <summary>Owns the candidate and the control twin, their load and unload, and the report of the current candidate.</summary>
internal sealed class DoppelrunRuntime : ICandidateSource, IAsyncDisposable
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(30);
    private readonly DoppelrunOptions _options;
    private readonly CandidateLoader _loader;
    private readonly bool _insideCandidate;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private LoadedCandidate? _candidate;
    private LoadedCandidate? _control;
    private ReportBuilder _report;
    private CandidateInfo? _info;

    public DoppelrunRuntime(IOptions<DoppelrunOptions> options, IHostEnvironment environment, IServiceProvider services)
    {
        _options = options.Value;
        _loader = new CandidateLoader(_options, environment.EnvironmentName);
        _insideCandidate = services.GetService<CandidateMarker>() is not null;
        _report = NewReport();
    }

    public CandidateSlot? Candidate { get; private set; }

    public CandidateSlot? Control { get; private set; }

    public LoadState State { get; private set; }

    public string? LoadError { get; private set; }

    public string ControlState { get; private set; } = "off";

    public UnloadResult? LastUnload { get; private set; }

    public CandidateInfo? Info => _info;

    public string? CandidateDirectory => _candidate?.Directory;

    /// <summary>Exchanges compared for the current candidate.</summary>
    public int ReportExchanges => Volatile.Read(ref _report).Count;

    public void Completed(Exchange exchange) => Volatile.Read(ref _report).Add(exchange);

    /// <summary>Records that a pushed candidate was refused before loading (for example by the IL scan).</summary>
    public async Task RefusedAsync(CandidateInfo info, string error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(info);
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A refused push must not relabel a candidate that is still running and mirroring.
            if (_candidate is null)
            {
                _info = info;
                if (State != LoadState.Blocked)
                {
                    State = LoadState.LoadFailed;
                }
            }

            LoadError = $"{error} (pushed: {info.Label})";
        }
        finally
        {
            _operations.Release();
        }
    }

    /// <summary>The report of the current (or last) candidate.</summary>
    public Contracts.Report BuildReport(DateTimeOffset? since, DateTimeOffset? generatedAt) =>
        Volatile.Read(ref _report).Build(_info ?? new CandidateInfo { Label = "none" }, generatedAt, since);

    /// <summary>Unloads the current candidate (verifying it), then loads and starts the build in <paramref name="directory"/>.</summary>
    public async Task PushAsync(string directory, string entry, CandidateInfo info, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (_insideCandidate)
        {
            throw new CandidateLoadException("inside_candidate", "Doppelrun does not load candidates inside a candidate");
        }

        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == LoadState.Blocked)
            {
                throw new CandidateLoadException("blocked_by_leak", "a previous candidate leaked; restart the process to load another");
            }

            await UnloadCurrentAsync().ConfigureAwait(false);
            if (State == LoadState.Blocked)
            {
                throw new CandidateLoadException("blocked_by_leak", "the previous candidate leaked on unload; restart the process to load another");
            }

            State = LoadState.Loading;
            LoadError = null;
            try
            {
                var loaded = await _loader.LoadAsync(directory, entry, info.Label, info.Sha, cancellationToken).ConfigureAwait(false);
                _candidate = loaded;
                _info = info;
                Volatile.Write(ref _report, NewReport());
                await EnsureControlAsync(entry, cancellationToken).ConfigureAwait(false);
                Candidate = new CandidateSlot(loaded.Instance!);
                State = LoadState.Loaded;
            }
            catch (CandidateLoadException e)
            {
                State = e.Reason == "blocked_by_leak" ? LoadState.Blocked : LoadState.LoadFailed;
                LoadError = $"{e.Reason}: {e.Message}";
                throw;
            }
            catch (Exception e)
            {
                // Cancelled or failed after the candidate was loaded but before it started mirroring: unload it
                // rather than leave a loaded build that nothing can reach.
                Candidate = null;
                if (_candidate is { } orphan)
                {
                    _candidate = null;
                    LastUnload = await orphan.UnloadAsync(CancellationToken.None).ConfigureAwait(false);
                }

                State = LastUnload is { Leak: true } ? LoadState.Blocked : LoadState.LoadFailed;
                LoadError = $"{e.GetType().Name}: {e.Message}";
                throw;
            }
        }
        finally
        {
            _operations.Release();
        }
    }

    /// <summary>Unloads the current candidate and verifies it was collected.</summary>
    public async Task<UnloadResult?> UnloadAsync(CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await UnloadCurrentAsync().ConfigureAwait(false);
        }
        finally
        {
            _operations.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await UnloadCurrentAsync().ConfigureAwait(false);
        if (_control is { } control)
        {
            _control = null;
            if (Control is { } slot)
            {
                Control = null;
                await slot.CloseAsync(DrainTimeout).ConfigureAwait(false);
            }

            await control.UnloadAsync().ConfigureAwait(false);
        }

        _operations.Dispose();
    }

    private async Task<UnloadResult?> UnloadCurrentAsync()
    {
        if (_candidate is not { } current)
        {
            return null;
        }

        var slot = Candidate;
        Candidate = null;
        if (slot is not null)
        {
            await slot.CloseAsync(DrainTimeout).ConfigureAwait(false);
        }

        _candidate = null;
        var result = await current.UnloadAsync().ConfigureAwait(false);
        LastUnload = result;
        State = result.Leak ? LoadState.Blocked : LoadState.None;
        return result;
    }

    private async Task EnsureControlAsync(string entry, CancellationToken cancellationToken)
    {
        if (!_options.ControlTwin || _control is not null)
        {
            return;
        }

        try
        {
            _control = await _loader.LoadAsync(_options.ControlTwinPath, entry, "control", null, cancellationToken).ConfigureAwait(false);
            Control = new CandidateSlot(_control.Instance!);
            ControlState = "loaded";
        }
        catch (CandidateLoadException e)
        {
            ControlState = $"load_failed: {e.Reason}: {e.Message}";
        }
    }

    private ReportBuilder NewReport() => new(new ReportOptions
    {
        UnorderedArrayEndpoints = new HashSet<string>(_options.UnorderedArrayEndpoints, StringComparer.Ordinal),
    });
}
