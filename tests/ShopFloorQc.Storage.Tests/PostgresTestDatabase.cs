using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShopFloorQc.Storage.Postgres;

namespace ShopFloorQc.Storage.Tests;

/// <summary>
/// Runs a test only when a PostgreSQL server is configured with <c>SHOPFLOORQC_TEST_POSTGRES</c> (an admin connection
/// string; CI uses a service container, locally any throwaway server). When <c>SHOPFLOORQC_REQUIRE_POSTGRES=1</c> the
/// test is never skipped, so a missing database fails the run instead of silently skipping.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (PostgresTestDatabase.AdminConnectionString is null && Environment.GetEnvironmentVariable("SHOPFLOORQC_REQUIRE_POSTGRES") != "1")
        {
            Skip = "SHOPFLOORQC_TEST_POSTGRES is not set";
        }
    }
}

/// <summary>A fresh, migrated database per test; dropped on dispose.</summary>
public sealed class PostgresTestDatabase : IAsyncDisposable
{
    private PostgresTestDatabase(string name, string connectionString)
    {
        Name = name;
        ConnectionString = connectionString;
    }

    public static string? AdminConnectionString => Environment.GetEnvironmentVariable("SHOPFLOORQC_TEST_POSTGRES");

    public string Name { get; }

    public string ConnectionString { get; }

    public static async Task<PostgresTestDatabase> CreateAsync(bool migrate = true)
    {
        var admin = AdminConnectionString ?? throw new InvalidOperationException("SHOPFLOORQC_TEST_POSTGRES is not set (required by SHOPFLOORQC_REQUIRE_POSTGRES=1).");
        var name = "sfqc_test_" + Guid.NewGuid().ToString("N"); // identifier built from a GUID only
        await using (var conn = new NpgsqlConnection(admin))
        {
            await conn.OpenAsync();
#pragma warning disable CA2100 // database names cannot be parameters; the name is a GUID, not input
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn);
#pragma warning restore CA2100
            await cmd.ExecuteNonQueryAsync();
        }

        var cs = new NpgsqlConnectionStringBuilder(admin) { Database = name, Pooling = false }.ConnectionString;
        var db = new PostgresTestDatabase(name, cs);
        if (migrate)
        {
            await using var context = db.CreateContext();
            await context.Database.MigrateAsync();
        }

        return db;
    }

    public QcDbContext CreateContext() => new(new DbContextOptionsBuilder<QcDbContext>().UseNpgsql(ConnectionString).Options);

    public EfQcStore CreateStore() => new(new Factory(this));

    public async ValueTask DisposeAsync()
    {
        await using var conn = new NpgsqlConnection(AdminConnectionString);
        await conn.OpenAsync();
#pragma warning disable CA2100
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{Name}\" WITH (FORCE)", conn);
#pragma warning restore CA2100
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class Factory(PostgresTestDatabase db) : IDbContextFactory<QcDbContext>
    {
        public QcDbContext CreateDbContext() => db.CreateContext();
    }
}
