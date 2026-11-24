using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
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
        // Unhandled exceptions -> RFC 9457 problem details without stack traces or messages. Binding failures
        // (BadHttpRequestException, thrown in Development) keep their 4xx status instead of becoming 500.
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = ex => ex is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
        });
        app.UseStatusCodePages();  // bare 4xx/5xx (e.g. unmatched routes) -> problem details
        app.Use(static async (context, next) =>
        {
            var headers = context.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers.CacheControl = "no-store";
            await next(context).ConfigureAwait(false);
        });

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
