using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Server.Kestrel.Core;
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
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddProblemDetails();
        services.AddOpenApi();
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
        NetworkExposure.EnsureLoopbackOnly(builder.Configuration);
        services.AddSingleton<BoundAddressGuard>();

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

        if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>($"{ApiOptions.SectionName}:{nameof(ApiOptions.ExposeOpenApi)}"))
        {
            app.MapOpenApi(); // /openapi/v1.json
        }

        // Status-only responses: health details (device names, errors) are not exposed over HTTP.
        app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapQcEndpoints();
        return app;
    }
}
