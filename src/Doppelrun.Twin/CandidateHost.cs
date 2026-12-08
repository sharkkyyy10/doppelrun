using System.Diagnostics;
using System.Reflection;
using Doppelrun.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Doppelrun.Twin;

/// <summary>
/// Runs a candidate's real <c>Program</c> on the in-memory <see cref="TestServer"/> (through
/// <see cref="WebApplicationFactory{TEntryPoint}"/>) inside its load context, and serves replayed requests.
/// The host process reaches it only through <see cref="ICandidate"/>.
/// </summary>
public sealed class CandidateHost : ICandidate
{
    private static readonly HashSet<string> SkippedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Transfer-Encoding", "Connection", ReplaySession.Header,
    };

    /// <summary>How long a start that timed out may take to wind down before it is treated as leaked.</summary>
    public static readonly TimeSpan StartGrace = TimeSpan.FromMinutes(6);

    private readonly IDisposable _factory;
    private readonly HttpClient _client;

    private CandidateHost(IDisposable factory, TestServer server)
    {
        _factory = factory;
        _client = new HttpClient(server.CreateHandler()) { BaseAddress = server.BaseAddress };
    }

    /// <summary>
    /// Starts the app whose entry point is in <paramref name="entryAssembly"/>. Throws <see cref="CandidateLoadException"/>
    /// with reason <c>no_host</c> when the app does not build a host, or <c>startup_timeout</c> when it takes too long.
    /// </summary>
    public static async Task<ICandidate> StartAsync(Assembly entryAssembly, CandidateSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entryAssembly);
        ArgumentNullException.ThrowIfNull(settings);
        var entryType = entryAssembly.EntryPoint?.DeclaringType
            ?? throw new CandidateLoadException("no_host", $"{entryAssembly.GetName().Name} has no entry point");
        var factoryType = typeof(TwinFactory<>).MakeGenericType(entryType);
        var factory = (ITwinFactory)Activator.CreateInstance(factoryType, settings)!;
        var start = Task.Run(factory.Start, cancellationToken);
        try
        {
            var server = await start.WaitAsync(settings.StartupTimeout, cancellationToken).ConfigureAwait(false);
            return new CandidateHost((IDisposable)factory, server);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException)
        {
            // The start keeps running on its own thread and briefly holds process-wide state (the AppContext base
            // directory, an environment variable). Wait for it to end before reporting, so the caller only lets the
            // next candidate start once this one is fully stopped.
            // The hosting resolver gives up on its own after five minutes, so this wait is bounded in practice; the
            // explicit grace keeps it bounded even if that changes. A start that still runs after it is reported as
            // a leak, because it may still hold process-wide state: no further candidate may load.
            try
            {
                await start.WaitAsync(StartGrace, CancellationToken.None).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new CandidateLoadException("blocked_by_leak", $"the host did not start within {settings.StartupTimeout.TotalSeconds:0} s and was still starting {StartGrace.TotalMinutes:0} min later");
            }
            catch (Exception)
            {
                // The start failed after the timeout; it is being discarded either way.
            }

            ((IDisposable)factory).Dispose();
            if (e is OperationCanceledException)
            {
                throw;
            }

            throw new CandidateLoadException("startup_timeout", $"the host did not start within {settings.StartupTimeout.TotalSeconds:0} s");
        }
        catch (Exception e) when (e is not CandidateLoadException)
        {
            ((IDisposable)factory).Dispose();
            var root = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
            var noHost = root is InvalidOperationException && (root.Message.Contains("IHost", StringComparison.Ordinal)
                || root.Message.Contains("CreateHostBuilder", StringComparison.Ordinal));
            throw new CandidateLoadException(noHost ? "no_host" : "startup_failed", $"{root.GetType().Name}: {root.Message}", root);
        }
    }

    /// <inheritdoc />
    public async Task<WireResponse> HandleAsync(WireRequest request, Tape tape, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tape);
        var session = new ReplaySession(tape);
        ReplaySession.Register(session);
        var clock = Stopwatch.StartNew();
        var response = new WireResponse();
        try
        {
            using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.PathAndQuery);
            if (!request.Body.IsEmpty)
            {
                message.Content = new ByteArrayContent(request.Body.ToArray());
            }

            foreach (var h in request.Headers.Where(h => !SkippedHeaders.Contains(h.Name)))
            {
                if (!message.Headers.TryAddWithoutValidation(h.Name, h.Value))
                {
                    message.Content ??= new ByteArrayContent([]);
                    message.Content.Headers.TryAddWithoutValidation(h.Name, h.Value);
                }
            }

            message.Headers.Add(ReplaySession.Header, session.Id);
            using var reply = await _client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            response.Status = (int)reply.StatusCode;
            response.Body = await reply.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            foreach (var h in reply.Headers.Concat(reply.Content.Headers).SelectMany(h => h.Value.Select(v => new Header(h.Key, v))))
            {
                response.Headers.Add(h);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            response.Status = 0;
            response.Error = $"{e.GetType().FullName}: {e.Message}";
        }
        finally
        {
            ReplaySession.Unregister(session);
            response.ElapsedMs = Math.Round(clock.Elapsed.TotalMilliseconds, 3);
            session.CopyTo(response);
        }

        return response;
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        _factory.Dispose();
        return ValueTask.CompletedTask;
    }

    private interface ITwinFactory
    {
        TestServer Start();
    }

    private sealed class TwinFactory<TEntryPoint>(CandidateSettings settings) : WebApplicationFactory<TEntryPoint>, ITwinFactory
        where TEntryPoint : class
    {
        private const string BaseDirectoryKey = "APP_CONTEXT_BASE_DIRECTORY";
        private object? _savedBaseDirectory;
        private bool _baseDirectoryRestored = true;

        public TestServer Start()
        {
            // WebApplicationFactory expects <entry>.deps.json in AppContext.BaseDirectory and resolves the content root
            // from TEST_CONTENTROOT_<NAME>. Point both at the candidate for the duration of the start; the base directory
            // is restored as soon as CreateHost runs, before any candidate code executes.
            var name = typeof(TEntryPoint).Assembly.GetName().Name!;
            var contentRootVariable = "ASPNETCORE_TEST_CONTENTROOT_" + name.ToUpperInvariant().Replace('.', '_');
            var depsFile = Path.Combine(AppContext.BaseDirectory, name + ".deps.json");
            if (!File.Exists(depsFile))
            {
                _savedBaseDirectory = AppContext.GetData(BaseDirectoryKey);
                _baseDirectoryRestored = false;
                AppContext.SetData(BaseDirectoryKey, settings.ContentRoot.EndsWith(Path.DirectorySeparatorChar) ? settings.ContentRoot : settings.ContentRoot + Path.DirectorySeparatorChar);
            }

            Environment.SetEnvironmentVariable(contentRootVariable, settings.ContentRoot);
            try
            {
                StartServer();
                return Server;
            }
            finally
            {
                RestoreBaseDirectory();
                Environment.SetEnvironmentVariable(contentRootVariable, null);
            }
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            RestoreBaseDirectory();
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseContentRoot(settings.ContentRoot);
            builder.UseEnvironment(settings.Environment);
            foreach (var (key, value) in settings.Configuration)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings.Configuration));
            builder.ConfigureTestServices(TwinServices.Install);
        }

        private void RestoreBaseDirectory()
        {
            if (!_baseDirectoryRestored)
            {
                _baseDirectoryRestored = true;
                AppContext.SetData(BaseDirectoryKey, _savedBaseDirectory);
            }
        }
    }
}
