using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace ShopFloorQc.Api;

/// <summary>
/// Run-time half of the network exposure guard: after the server has started, checks the addresses it actually
/// bound and stops the host (non-zero exit code) on any non-loopback address unless
/// <see cref="ApiOptions.AllowRemoteAccess"/> is set. Until the check has passed, every request is aborted, so the
/// API fails closed.
/// </summary>
public sealed partial class BoundAddressGuard(IServer server, IHostApplicationLifetime lifetime, IConfiguration configuration, ILogger<BoundAddressGuard> logger)
{
    private volatile bool verified;

    /// <summary>Exit code used when the guard stopped the host.</summary>
    public const int ExitCode = 3;

    /// <summary>True when the bound addresses were checked and accepted.</summary>
    public bool Verified => verified;

    /// <summary>True when the guard stopped the host because of a non-loopback bound address.</summary>
    public bool Failed { get; private set; }

    /// <summary>Check the bound addresses (called on ApplicationStarted).</summary>
    public void Verify()
    {
        if (configuration.GetValue<bool>($"{ApiOptions.SectionName}:{nameof(ApiOptions.AllowRemoteAccess)}"))
        {
            verified = true;
            return;
        }

        var problems = NetworkExposure.FindBoundProblems(server.Features.Get<IServerAddressesFeature>()?.Addresses);
        if (problems.Count == 0)
        {
            verified = true;
            return;
        }

        Failed = true;
        var summary = string.Join("; ", problems);
        LogRefused(logger, summary);
        lifetime.StopApplication();
    }

    /// <summary>Middleware: abort requests until <see cref="Verify"/> has accepted the bound addresses.</summary>
    public Task Gate(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        if (!verified)
        {
            context.Abort();
            return Task.CompletedTask;
        }

        return next(context);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Critical, Message = "Refusing to serve: {Problems}. Remote access is opt-in: set Api:AllowRemoteAccess=true only on a trusted network (no TLS or rate limiting yet, #41). Stopping.")]
    private static partial void LogRefused(ILogger logger, string problems);
}
