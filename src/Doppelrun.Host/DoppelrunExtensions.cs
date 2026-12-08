using Doppelrun.Host.Record;
using Doppelrun.Host.Run;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Doppelrun.Host;

/// <summary>Registers Doppelrun in an ASP.NET Core app.</summary>
public static class DoppelrunExtensions
{
    /// <summary>
    /// Adds Doppelrun. Call it after registering your <see cref="DbContext"/>s: every context registered so far gets the
    /// recording interceptor, and every <c>IHttpClientFactory</c> client gets the recording handler.
    /// </summary>
    public static IServiceCollection AddDoppelrun(this IServiceCollection services, Action<DoppelrunOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<DoppelrunOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<DoppelrunCounters>();
        services.TryAddSingleton<DoppelrunRuntime>();
        services.TryAddSingleton<ICandidateSource>(sp => sp.GetRequiredService<DoppelrunRuntime>());
        services.TryAddSingleton(sp => new CircuitBreaker(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton(sp => new Budget(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<DoppelrunOptions>>().Value));
        services.TryAddSingleton<Scheduler>();
        services.TryAddSingleton<IExchangeSink>(sp => sp.GetRequiredService<Scheduler>());
        services.AddHostedService(sp => sp.GetRequiredService<Scheduler>());
        services.ConfigureHttpClientDefaults(b => b.AddHttpMessageHandler(() => new RecordingHandler()));

        var interceptor = new RecordingInterceptor();
        foreach (var contextType in DbContextTypes(services).ToList())
        {
            ConfigureDbContext.MakeGenericMethod(contextType).Invoke(null, [services, (Action<DbContextOptionsBuilder>)(o => o.AddInterceptors(interceptor)), ServiceLifetime.Scoped]);
        }

        return services;
    }

    /// <summary>Adds the Doppelrun middleware. Put it first in the pipeline.</summary>
    public static IApplicationBuilder UseDoppelrun(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.UseMiddleware<DoppelrunMiddleware>();
    }

    private static System.Reflection.MethodInfo ConfigureDbContext { get; } = typeof(EntityFrameworkServiceCollectionExtensions)
        .GetMethods()
        .Single(m => m.Name == nameof(EntityFrameworkServiceCollectionExtensions.ConfigureDbContext)
            && m.GetGenericArguments().Length == 1
            && m.GetParameters() is [_, { ParameterType: var p }, _] && p == typeof(Action<DbContextOptionsBuilder>));

    /// <summary>DbContext types registered in <paramref name="services"/>.</summary>
    internal static IEnumerable<Type> DbContextTypes(IServiceCollection services) => services
        .Select(d => d.ServiceType)
        .Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false } && typeof(DbContext).IsAssignableFrom(t))
        .Distinct();
}
