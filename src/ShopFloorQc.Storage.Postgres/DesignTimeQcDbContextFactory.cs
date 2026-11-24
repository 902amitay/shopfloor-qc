using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ShopFloorQc.Storage.Postgres;

/// <summary>
/// Used by <c>dotnet ef</c> only. Creating migrations needs no database; for <c>dotnet ef database update</c> set
/// <c>ConnectionStrings__ShopFloorQc</c>. The fallback below has no credentials.
/// </summary>
internal sealed class DesignTimeQcDbContextFactory : IDesignTimeDbContextFactory<QcDbContext>
{
    public QcDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable($"ConnectionStrings__{StorageOptions.ConnectionStringName}")
            ?? "Host=localhost;Database=shopfloorqc";
        var options = new DbContextOptionsBuilder<QcDbContext>().UseNpgsql(connectionString).Options;
        return new QcDbContext(options);
    }
}
