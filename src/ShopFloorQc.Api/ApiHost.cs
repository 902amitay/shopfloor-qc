using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShopFloorQc.Storage;
using ShopFloorQc.Storage.Postgres;

namespace ShopFloorQc.Api;

/// <summary>Service registration and request pipeline of the Web API (shared by Program and tests).</summary>
public static class ApiHost
{
    /// <summary>Register services.</summary>
    public static WebApplicationBuilder AddShopFloorApi(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        services.AddOptions<ApiOptions>().Bind(builder.Configuration.GetSection(ApiOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<CapabilityOptions>().Bind(builder.Configuration.GetSection(CapabilityOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<CapabilityOptions>, CapabilityOptionsValidator>();
        services.AddOptions<SessionOptions>()
            .Bind(builder.Configuration.GetSection(SessionOptions.SectionName))
            .Validate(
                o => o.LifetimeMinutes >= SessionOptions.MinLifetimeMinutes && o.LifetimeMinutes <= SessionOptions.MaxLifetimeMinutes,
                $"{SessionOptions.SectionName}:{nameof(SessionOptions.LifetimeMinutes)} must be between {SessionOptions.MinLifetimeMinutes} and {SessionOptions.MaxLifetimeMinutes} (inclusive).")
            .ValidateOnStart();
        services.AddSingleton(sp => SessionSecurity.FromConfiguration(sp.GetRequiredService<IConfiguration>()));
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddProblemDetails();
        services.AddOpenApi(o => o.AddDocumentTransformer((document, _, _) => ApiAuthentication.AddBearerSecurityScheme(document)));
        services.AddShopFloorAuthentication();
        services.AddShopFloorProtection(builder.Configuration);
        services.AddHealthChecks().AddCheck<StoreHealthCheck>("store", tags: ["ready"]);
        services.Configure<KestrelServerOptions>(o => o.AddServerHeader = false);

        // Host filtering runs inside our pipeline (after the security headers and status code pages) instead of
        // the framework's start-up filter, so a rejected Host gets a problem details body and the headers.
        var hostFilter = services.FirstOrDefault(d => d.ServiceType == typeof(IStartupFilter) && d.ImplementationType?.Name == "HostFilteringStartupFilter");
        if (hostFilter is not null)
        {
            services.Remove(hostFilter);
        }

        services.PostConfigure<HostFilteringOptions>(o => o.IncludeFailureMessage = false);
        NetworkExposure.EnsureLoopbackOnly(builder.Configuration); // first: exposure problems are reported before auth problems
        ApiAuthentication.EnsureConfigured(builder.Configuration, builder.Environment);
        services.AddSingleton<BoundAddressGuard>();
        services.TryAddSingleton(TimeProvider.System);

        // Storage:Provider = InMemory (default) or Postgres (ConnectionStrings:ShopFloorQc from env/user-secrets).
        var provider = services.AddQcStorage(builder.Configuration, StorageProvider.InMemory);
        if (provider == StorageProvider.None)
        {
            throw new InvalidOperationException("The API needs a store: set Storage:Provider to InMemory or Postgres.");
        }
        return builder;
    }

    /// <summary>Configure the request pipeline and endpoints.</summary>
    public static WebApplication UseShopFloorApi(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var sessionOptions = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<SessionOptions>>().Value;
        SessionOptions.EnsureValid(sessionOptions, app.Environment, app.Logger);
        // In Development an unconfigured API must still start (protected endpoints return 401). Outside
        // Development, token-exchange login needs a local symmetric key to issue the short-lived session JWT.
        if (SessionOptions.SessionLoginEnabled(sessionOptions)
            && !app.Services.GetRequiredService<SessionSecurity>().CanIssue
            && !app.Environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Refusing to start: token-exchange login is enabled but no local symmetric SigningKey is configured, so a session token cannot be issued.");
        }

        // Fail closed: requests are aborted until the actually bound addresses have been checked.
        var guard = app.Services.GetRequiredService<BoundAddressGuard>();
        app.Lifetime.ApplicationStarted.Register(guard.Verify);
        app.Use(guard.Gate);
        // Unhandled exceptions -> RFC 9457 problem details without stack traces or messages. Binding failures
        // (BadHttpRequestException, thrown in Development) keep their 4xx status instead of becoming 500.
        // Security headers first, applied when the response starts, so they also survive the exception handler
        // clearing the response (500) and cover host-filter rejections.
        app.Use(static (context, next) =>
        {
            context.Response.OnStarting(static state =>
            {
                var headers = ((HttpResponse)state).Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers["Referrer-Policy"] = "no-referrer";
                headers.CacheControl = "no-store";
                return Task.CompletedTask;
            }, context.Response);
            return next(context);
        });
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = ex => ex is Microsoft.AspNetCore.Http.BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
        });
        app.UseStatusCodePages();  // bare 4xx/5xx (e.g. unmatched routes, rejected Host) -> problem details
        app.UseHostFiltering();
        app.UseAuthentication();
        // Rate limiting after authentication (partition by token issuer + subject, else IP) and before authorization, so
        // floods of unauthenticated or forbidden requests are limited too.
        app.UseRateLimiter();
        // Cookie-authenticated mutations need a CSRF token and a same-origin / allowed Origin check. Bearer-header
        // requests are exempt: the browser does not attach Authorization automatically, so they are not cookie CSRF.
        app.UseSessionCookieCsrf();
        app.UseAuthorization(); // fallback policy: authenticated user required unless an endpoint allows anonymous
        app.UseRequestTimeouts();

        if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>($"{ApiOptions.SectionName}:{nameof(ApiOptions.ExposeOpenApi)}"))
        {
            var openApi = app.MapOpenApi().RequireRateLimiting(ApiProtection.RateLimitPolicy); // /openapi/v1.json
            if (app.Environment.IsDevelopment())
            {
                openApi.AllowAnonymous(); // outside Development the document needs a token (fallback policy)
            }
        }

        // Status-only responses: health details (device names, errors) are not exposed over HTTP.
        // Both are anonymous (container health checks and load balancers have no token) and status-only.
        // Not rate limited and no request timeout: health checks must not be throttled.
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous().DisableRateLimiting().DisableRequestTimeout();
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous().DisableRateLimiting().DisableRequestTimeout();
        app.MapSessionEndpoints();
        app.MapQcEndpoints();
        return app;
    }
}
