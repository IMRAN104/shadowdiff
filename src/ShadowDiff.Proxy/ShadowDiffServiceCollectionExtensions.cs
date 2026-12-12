using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ShadowDiff.Core.Diffing;
using ShadowDiff.Proxy.Capture;
using ShadowDiff.Proxy.Dashboard;
using ShadowDiff.Proxy.Options;
using ShadowDiff.Proxy.Queueing;
using ShadowDiff.Proxy.Shadowing;
using ShadowDiff.Proxy.Storage;

namespace ShadowDiff.Proxy;

public static class ShadowDiffServiceCollectionExtensions
{
    /// <summary>Registers options, queue, metrics, store, shadow client and worker.</summary>
    public static IServiceCollection AddShadowDiff(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ShadowDiffOptions>()
            .Bind(configuration.GetSection(ShadowDiffOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ShadowDiffOptions>, ShadowDiffOptionsValidator>();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ShadowMetrics>();
        services.AddSingleton<ShadowQueue>();
        services.AddSingleton<IDiffStore>(sp => new InMemoryDiffStore(
            InMemoryDiffStore.DefaultMaxEndpoints,
            InMemoryDiffStore.DefaultMaxDiffKeysPerEndpoint,
            sp.GetRequiredService<IOptions<ShadowDiffOptions>>().Value.RetainExamples));
        services.AddSingleton(sp => ShadowDiffOptionsValidator.BuildRules(sp.GetRequiredService<IOptions<ShadowDiffOptions>>().Value));

        services.AddHttpClient(HttpShadowClient.ClientName, http =>
            {
                // No HttpClient.Timeout: HttpShadowClient arms a per-job linked deadline for
                // ShadowTimeout, and a second timer racing it could surface a raw
                // TaskCanceledException instead of TimeoutException. The linked deadline is
                // the only timer.
                http.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.None,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            });
        services.AddSingleton<IShadowClient, HttpShadowClient>();
        services.AddHostedService<ShadowWorker>();

        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        return services;
    }

    /// <summary>
    /// Maps <c>GET /shadowdiff/stats</c> (JSON) and <c>GET /shadowdiff</c> (HTML dashboard).
    /// Both routes sit behind HTTP Basic authorization: the password must equal the configured
    /// <see cref="ShadowDiffOptions.DiagnosticsKey"/> (any user name). When no key is configured the
    /// routes fail closed and reject every request — the diagnostics output can contain captured
    /// response data, so it is never served anonymously.
    /// </summary>
    public static IEndpointRouteBuilder MapShadowDiff(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ShadowTeeMiddleware.DiagnosticsPathPrefix);

        group.AddEndpointFilter(async (context, next) =>
        {
            var key = context.HttpContext.RequestServices
                .GetRequiredService<IOptions<ShadowDiffOptions>>().Value.DiagnosticsKey;
            if (DiagnosticsAuthorization.IsAuthorized(context.HttpContext.Request, key))
            {
                return await next(context);
            }

            context.HttpContext.Response.Headers.WWWAuthenticate = "Basic realm=\"shadowdiff\"";
            return Results.Unauthorized();
        });

        group.MapGet("/stats", (ShadowMetrics metrics, ShadowQueue queue, IDiffStore store, TimeProvider time) =>
            Results.Ok(ShadowDiffStats.Create(metrics, queue, store, time)));

        group.MapGet("/", (ShadowMetrics metrics, ShadowQueue queue, IDiffStore store, TimeProvider time) =>
            Results.Content(DashboardRenderer.Render(ShadowDiffStats.Create(metrics, queue, store, time)), "text/html; charset=utf-8"));

        // Keep unmatched /shadowdiff/* paths and methods inside the diagnostics group so they
        // never fall through to YARP's catch-all route.
        group.Map("/{**rest}", () => Results.NotFound());

        return endpoints;
    }
}
