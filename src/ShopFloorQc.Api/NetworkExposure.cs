using System.Net;

namespace ShopFloorQc.Api;

/// <summary>
/// Start-up guard for the unauthenticated API: listen URLs must be loopback and <c>AllowedHosts</c> must not be a
/// wildcard, unless <see cref="ApiOptions.AllowRemoteAccess"/> is set.
/// </summary>
public static class NetworkExposure
{
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]", "::1"];

    /// <summary>Throw when the configuration exposes the API beyond loopback without the explicit opt-in.</summary>
    public static void EnsureLoopbackOnly(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.GetValue<bool>($"{ApiOptions.SectionName}:{nameof(ApiOptions.AllowRemoteAccess)}"))
        {
            return;
        }

        var problems = new List<string>(FindProblems(configuration["urls"], configuration["AllowedHosts"]));

        // Kestrel:Endpoints:{name}:Url (appsettings, env Kestrel__Endpoints__Http__Url, or --Kestrel:Endpoints:Http:Url)
        // overrides Urls. A hostname other than localhost makes Kestrel bind all interfaces.
        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            var url = endpoint["Url"];
            if (!string.IsNullOrWhiteSpace(url) && !IsLoopbackUrl(url.Trim()))
            {
                problems.Add($"Kestrel endpoint '{endpoint.Key}' URL '{url}' is not loopback");
            }
        }

        // HTTP_PORTS / HTTPS_PORTS (e.g. ASPNETCORE_HTTP_PORTS=8080 in the official container images) bind all interfaces.
        foreach (var key in new[] { "http_ports", "https_ports" })
        {
            if (!string.IsNullOrWhiteSpace(configuration[key]))
            {
                problems.Add($"{key} '{configuration[key]}' binds all interfaces");
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"Refusing to start: {string.Join("; ", problems)}. Remote access is opt-in: set Api:AllowRemoteAccess=true only on a trusted network (no TLS or rate limiting yet, #41).");
        }
    }

    /// <summary>
    /// Addresses the server actually bound that are not loopback. Catches bindings that configuration validation
    /// cannot see (code-level <c>Listen*</c> calls, new configuration sources). Returns no problems when the server
    /// reports no addresses feature (in-memory test server: no network listener).
    /// </summary>
    public static IReadOnlyList<string> FindBoundProblems(IEnumerable<string>? boundAddresses) =>
        (boundAddresses ?? []).Where(a => !IsLoopbackUrl(a)).Select(a => $"bound address '{a}' is not loopback").ToList();

    /// <summary>Non-loopback listen URLs, and missing, wildcard or non-loopback allowed hosts. No URLs means Kestrel's loopback default.</summary>
    public static IReadOnlyList<string> FindProblems(string? urls, string? allowedHosts)
    {
        var problems = new List<string>();
        foreach (var url in Split(urls))
        {
            if (!IsLoopbackUrl(url))
            {
                problems.Add($"listen URL '{url}' is not loopback");
            }
        }

        if (Split(allowedHosts).Length == 0)
        {
            problems.Add("AllowedHosts is not set (host filtering would accept any Host header)");
        }

        foreach (var host in Split(allowedHosts))
        {
            if (!LoopbackHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
            {
                problems.Add($"AllowedHosts entry '{host}' is not loopback");
            }
        }

        return problems;
    }

    /// <summary>True for http(s) URLs whose host is localhost or a loopback IP address.</summary>
    public static bool IsLoopbackUrl(string url)
    {
        // Kestrel wildcards (http://+:80, http://*:80) are not valid URIs; they bind all interfaces.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host;
        return string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
    }

    private static string[] Split(string? value) =>
        (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
