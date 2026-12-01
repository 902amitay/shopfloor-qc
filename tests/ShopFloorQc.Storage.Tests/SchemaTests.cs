using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShopFloorQc.Storage.Postgres;

namespace ShopFloorQc.Storage.Tests;

public class SchemaTests
{
    [Fact]
    public void Model_HasNoChangesMissingFromMigrations()
    {
        // No connection needed: compares the EF model with the latest migration snapshot.
        using var context = new QcDbContext(new DbContextOptionsBuilder<QcDbContext>().UseNpgsql("Host=localhost;Database=unused").Options);

        Assert.False(context.Database.HasPendingModelChanges(), "Model changed without a migration: run dotnet ef migrations add");
        Assert.Contains(context.Database.GetMigrations(), m => m.EndsWith("_InitialSchema", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task Migrations_ApplyToEmptyDatabase_AndAreIdempotent()
    {
        await using var db = await PostgresTestDatabase.CreateAsync(migrate: false);
        await using var context = db.CreateContext();

        await context.Database.MigrateAsync();
        await context.Database.MigrateAsync();

        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        var tables = await context.Database
            .SqlQuery<string>($"SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name")
            .ToListAsync();
        Assert.Equal(["__EFMigrationsHistory", "alerts", "device_status", "measurements", "spc_limits", "violations"], tables);
    }

    [PostgresFact]
    public async Task CheckConstraints_RejectInvalidRows()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var store = db.CreateStore();
        var t = DateTimeOffset.UtcNow;

        await Assert.ThrowsAsync<DbUpdateException>(() => store.AddViolationsAsync([new ViolationRecord("d", "c", 5, 1, t)], default));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => store.UpsertLimitsAsync(new LimitsRecord("d", "c", 1, 0, 1, 1, 0, 25, t), default));
        Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
    }

    [PostgresFact]
    public async Task Names_LongerThan100_AreRejectedByTheSchema()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => db.CreateStore().AddMeasurementsAsync([new MeasurementRecord(new string('a', 101), "c", 1, DateTimeOffset.UtcNow)], default));
    }

    [PostgresFact]
    public async Task ParameterizedSql_StoresHostileNamesLiterally()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var store = db.CreateStore();
        const string hostile = "x'); DROP TABLE measurements; --";

        await store.UpsertDeviceStatusAsync(new DeviceStatusRecord(hostile, "Connected", null, null, 0, DateTimeOffset.UtcNow), default);
        await store.UpsertLimitsAsync(new LimitsRecord(hostile, hostile, 1, 1, 4, -2, 3.3, 25, DateTimeOffset.UtcNow), default);

        Assert.Equal(hostile, Assert.Single(await store.ListDevicesAsync(default)).Device);
        Assert.NotNull(await store.GetLimitsAsync(hostile, hostile, default));
        Assert.Empty(await store.ListCharacteristicsAsync(null, default)); // measurements table still exists
    }

    [Fact]
    public async Task Ping_UnreachableServer_ReturnsFalse()
    {
        var services = new ServiceCollection().AddPostgresQcStore("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=placeholder;Timeout=3").BuildServiceProvider();
        await using var _ = services;

        Assert.False(await services.GetRequiredService<IQcStore>().PingAsync(default));
    }
}

public class StorageRegistrationTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void Postgres_WithoutConnectionString_FailsWithGuidance()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddQcStorage(Config(("Storage:Provider", "Postgres")), StorageProvider.InMemory));

        Assert.Contains("ConnectionStrings__ShopFloorQc", ex.Message, StringComparison.Ordinal);
        Assert.Contains("user-secrets", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_And_ExplicitProviders()
    {
        var none = new ServiceCollection();
        var memory = new ServiceCollection();
        var postgres = new ServiceCollection();

        Assert.Equal(StorageProvider.None, none.AddQcStorage(Config(), StorageProvider.None));
        Assert.Equal(StorageProvider.InMemory, memory.AddQcStorage(Config(), StorageProvider.InMemory));
        Assert.Equal(StorageProvider.Postgres, postgres.AddQcStorage(Config(("Storage:Provider", "postgres"), ("ConnectionStrings:ShopFloorQc", "Host=db;Database=x")), StorageProvider.None));

        Assert.DoesNotContain(none, d => d.ServiceType == typeof(IQcStore));
        Assert.Contains(memory, d => d.ImplementationType == typeof(InMemoryQcStore));
        Assert.Contains(postgres, d => d.ImplementationType == typeof(EfQcStore));
        Assert.DoesNotContain(postgres, d => d.ImplementationType?.Name == "QcMigrationHostedService");
    }

    [Fact]
    public void MigrateOnStartup_RegistersMigrationService()
    {
        var services = new ServiceCollection();
        services.AddQcStorage(Config(("Storage:Provider", "Postgres"), ("Storage:MigrateOnStartup", "true"), ("ConnectionStrings:ShopFloorQc", "Host=db;Database=x")), StorageProvider.None);

        Assert.Contains(services, d => d.ImplementationType?.Name == "QcMigrationHostedService");
    }

    [Fact]
    public void CommittedConfig_ContainsNoConnectionStrings()
    {
        var root = FindRepoRoot();
        var files = new[] { "src", "tools" }
            .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(root, dir), "appsettings*.json", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("ConnectionStrings", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);

            // Connection-string credentials under any key (e.g. "Db": "Host=x;Pwd=...").
            Assert.DoesNotMatch(SecretAssignment, text);
        }
    }

    /// <summary>Credential assignments as used in connection strings (Password=, Pwd=, Psw=, Passwd=).</summary>
    private const string SecretAssignment = @"(?i)\b(pwd|psw|password|passwd)\s*=";

    [Theory]
    [InlineData("Host=db;Password=x")]
    [InlineData("Host=db;Pwd=x")]
    [InlineData("Host=db;PSW = x")]
    [InlineData("Server=db;passwd=x")]
    public void SecretAssignmentPattern_MatchesCredentialKeys(string value) => Assert.Matches(SecretAssignment, value);

    [Fact]
    public void Compose_DatabasePassword_ComesOnlyFromEnvironment()
    {
        var root = FindRepoRoot();
        var compose = File.ReadAllText(Path.Combine(root, "compose.yaml"));
        var example = File.ReadAllLines(Path.Combine(root, ".env.example"));

        // Every credential in compose.yaml comes from a required variable (see ComposeCredentialScanner).
        Assert.Empty(ComposeCredentialScanner.FindProblems(compose));
        Assert.Contains("${POSTGRES_PASSWORD:?", compose, StringComparison.Ordinal);

        // The committed example leaves the password empty, so copying it unchanged cannot start the stack.
        Assert.Contains("POSTGRES_PASSWORD=", example);
        Assert.DoesNotContain(example, l => l.StartsWith("POSTGRES_PASSWORD=", StringComparison.Ordinal) && l.Length > "POSTGRES_PASSWORD=".Length);
    }

    public static TheoryData<string> LegitimateCompose => new()
    {
        "    environment:\n      POSTGRES_PASSWORD: ${POSTGRES_PASSWORD:?set POSTGRES_PASSWORD in .env}",
        "      PGPASSWORD: ${POSTGRES_PASSWORD:?set it}",
        "      POSTGRES_PASSWORD_FILE: /run/secrets/db_password",
        "      - POSTGRES_PASSWORD_FILE=/run/secrets/db_password",
        "    secrets: [db_password]",
        "    secrets:\n      - db_password\n      - source: api_key\n        target: api_key",
        "secrets:\n  db_password:\n    file: ./secrets/db_password.txt\n  api_token:\n    environment: API_TOKEN",
        "      HTTP_PASSTHROUGH: \"false\"",
        "      KEYBOARD_LAYOUT: us",
        "      Authentication__Schemes__Bearer__SigningKeys__0__Issuer: shopfloorqc",
        "      Authentication__Schemes__Bearer__SigningKeys__0__Value: ${API_JWT_SIGNING_KEY:?set it}",
        "      ConnectionStrings__Db: \"Host=db;Username=${U};Password=${POSTGRES_PASSWORD:?set it}\"",
        "      # PGPASSWORD: hunter2 (comment)",
        "      DB_PASSWORD: \"${DB_PASSWORD:?set it}\"",
    };

    [Theory]
    [MemberData(nameof(LegitimateCompose))]
    public void ComposeScanner_AcceptsLegitimateForms(string yaml) => Assert.Empty(ComposeCredentialScanner.FindProblems(yaml));

    public static TheoryData<string> LiteralCredentials => new()
    {
        "      PGPASSWORD: hunter2",
        "      - DB_PASSWD=hunter2",
        "      PGPASSWORD: ${POSTGRES_PASSWORD:-devpass}",
        "      PGPASSWORD: ${POSTGRES_PASSWORD}",
        "      PGPASSWORD: \"${X:?e}hunter2\"",
        "      PGPASSWORD: hunter2${X:?e}",
        "      POSTGRES_SECRET: s3cr3t",
        "      DB_PW: hunter2",
        "      API_KEY: abc123",
        "      ApiKey: abc123",
        "      AUTH_TOKEN: abc123",
        "      \"Api_Secret\": \"abc\"",
        "      db_pwd: abc",
        "      POSTGRES_PASSWORD_FILE: ./db_password.txt",
        "      Authentication__Schemes__Bearer__SigningKeys__0__Value: c2VjcmV0",
        "      ConnectionStrings__Db: \"Host=db;Password=hunter2\"",
        "      ConnectionStrings__Db: \"Host=db;Pwd=${X:?e}x\"",
        "    secrets: [db_password]\n    environment:\n      DB_PW: hunter2", // the secrets: skip ends at the next key
    };

    [Theory]
    [MemberData(nameof(LiteralCredentials))]
    public void ComposeScanner_RejectsLiteralCredentials(string yaml) => Assert.NotEmpty(ComposeCredentialScanner.FindProblems(yaml));

    [Fact]
    public void Compose_ApiAuthentication_ComesOnlyFromRequiredVariables()
    {
        var root = FindRepoRoot();
        var compose = File.ReadAllText(Path.Combine(root, "compose.yaml"));
        var example = File.ReadAllLines(Path.Combine(root, ".env.example"));

        // The API runs as Production in compose, so all four bearer settings must be present and required (#20).
        foreach (var (key, variable) in new[]
        {
            ("Authentication__Schemes__Bearer__ValidIssuer", "API_JWT_ISSUER"),
            ("Authentication__Schemes__Bearer__ValidAudiences__0", "API_JWT_AUDIENCE"),
            ("Authentication__Schemes__Bearer__SigningKeys__0__Issuer", "API_JWT_ISSUER"),
            ("Authentication__Schemes__Bearer__SigningKeys__0__Value", "API_JWT_SIGNING_KEY"),
        })
        {
            Assert.Matches($@"(?m)^\s+{key}: \$\{{{variable}:\?[^}}]+\}}\s*$", compose);
        }

        // The committed example leaves the signing key empty, so compose refuses to start until it is set.
        Assert.Contains("API_JWT_SIGNING_KEY=", example);
        Assert.DoesNotContain(example, l => l.StartsWith("API_JWT_SIGNING_KEY=", StringComparison.Ordinal) && l.Length > "API_JWT_SIGNING_KEY=".Length);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShopFloorQc.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }
}
