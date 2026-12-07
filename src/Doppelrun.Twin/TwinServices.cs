using Doppelrun.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Doppelrun.Twin;

/// <summary>Replaces the candidate's I/O services so that nothing it does leaves the process.</summary>
public static class TwinServices
{
    /// <summary>
    /// Installs the replacements (runs after the candidate's own registrations): HTTP clients get <see cref="ReplayHandler"/>,
    /// every DbContext gets the replay interceptors, <see cref="TimeProvider"/> is frozen per request, and logs go to the exchange.
    /// </summary>
    public static void Install(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(new CandidateMarker());
        services.AddSingleton<IStartupFilter, ReplayStartupFilter>();

        // Replay handlers are stateless, so handler chains never expire: an expiry timer in the global timer queue
        // would keep the candidate's service provider, and so its whole load context, alive after unload.
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(() => new ReplayHandler()).SetHandlerLifetime(Timeout.InfiniteTimeSpan));
        services.ConfigureAll<HttpClientFactoryOptions>(o =>
        {
            o.HandlerLifetime = Timeout.InfiniteTimeSpan;
            o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = new ReplayHandler());
        });

        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(ReplayTimeProvider.Instance);

        services.AddLogging(b =>
        {
            b.ClearProviders();
            b.AddProvider(new SessionLoggerProvider());
        });

        if (HasDbContexts(services))
        {
            EfReplay.Install(services);
        }
    }

    /// <summary>True when a registered service derives from EF Core's DbContext (checked by name, without loading EF).</summary>
    internal static bool HasDbContexts(IServiceCollection services) => services.Any(d => IsDbContext(d.ServiceType));

    internal static bool IsDbContext(Type type)
    {
        if (type.IsAbstract || type.IsInterface || type.ContainsGenericParameters)
        {
            return false;
        }

        for (var t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.FullName == "Microsoft.EntityFrameworkCore.DbContext")
            {
                return true;
            }
        }

        return false;
    }

    private sealed class ReplayStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (HttpContext context, RequestDelegate nextDelegate) =>
            {
                var id = context.Request.Headers[ReplaySession.Header].ToString();
                context.Request.Headers.Remove(ReplaySession.Header);
                ReplaySession.Current = id.Length > 0 ? ReplaySession.Find(id) : null;
                try
                {
                    await nextDelegate(context).ConfigureAwait(false);
                }
                finally
                {
                    ReplaySession.Current = null;
                }
            });
            next(app);
        };
    }
}

/// <summary>EF Core part of the replacements; kept separate so candidates without EF Core never load it.</summary>
internal static class EfReplay
{
    private static readonly ReplayInterceptor Commands = new();
    private static readonly ReplayConnectionInterceptor Connections = new();
    private static readonly ReplayTransactionInterceptor Transactions = new();

    public static void Install(IServiceCollection services)
    {
        var configure = typeof(EntityFrameworkServiceCollectionExtensions)
            .GetMethods()
            .Single(m => m.Name == "ConfigureDbContext"
                && m.GetGenericArguments().Length == 1
                && m.GetParameters() is [_, { ParameterType: var p }, _] && p == typeof(Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder>));
        Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> add = o => o.AddInterceptors(Commands, Connections, Transactions);
        foreach (var contextType in services.Select(d => d.ServiceType).Where(TwinServices.IsDbContext).Distinct().ToList())
        {
            configure.MakeGenericMethod(contextType).Invoke(null, [services, add, ServiceLifetime.Scoped]);
        }
    }
}

/// <summary>
/// Time as seen by the candidate: frozen at the primary request's start instant. Timers advance the request's clock
/// by their own due time, so awaited delays complete immediately and deterministically.
/// </summary>
internal sealed class ReplayTimeProvider : TimeProvider
{
    public static ReplayTimeProvider Instance { get; } = new();

    public override DateTimeOffset GetUtcNow() => ReplaySession.Current?.Time.GetUtcNow() ?? System.GetUtcNow();

    public override long GetTimestamp() => ReplaySession.Current?.Time.GetTimestamp() ?? System.GetTimestamp();

    public override long TimestampFrequency => System.TimestampFrequency;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var session = ReplaySession.Current;
        if (session is null)
        {
            return System.CreateTimer(callback, state, dueTime, period);
        }

        var timer = session.Time.CreateTimer(callback, state, dueTime, period);
        if (dueTime > TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan)
        {
            _ = Task.Run(() => session.Time.Advance(dueTime));
        }

        return timer;
    }
}

/// <summary>Sends candidate log lines to the exchange being replayed (at most 200 per exchange).</summary>
internal sealed class SessionLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new SessionLogger(categoryName);

    public void Dispose()
    {
    }

    private sealed class SessionLogger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information && ReplaySession.Current is not null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            ReplaySession.Current?.Log($"{logLevel} {category}: {formatter(state, exception)}{(exception is null ? string.Empty : " " + exception.GetType().Name)}");
        }
    }
}
