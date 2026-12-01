# Storage (EF Core + PostgreSQL)

The gateway writes and the Web API reads through `IQcStore` (`src/ShopFloorQc.Storage`). Two implementations:

| Provider | Project | Use |
|---|---|---|
| `InMemory` | `ShopFloorQc.Storage` | Tests and local runs of the API alone (default for the API) |
| `Postgres` | `ShopFloorQc.Storage.Postgres` | Shared database between gateway and API; EF Core 10 + Npgsql |
| `None` | - | Gateway default: nothing is persisted (previous behaviour) |

## Schema

Created by the EF Core migrations in `src/ShopFloorQc.Storage.Postgres/Migrations`. snake_case names, timestamps
as `timestamptz` in UTC.

| Table | Key | Columns | Indexes / constraints |
|---|---|---|---|
| `measurements` | `id` identity | device, characteristic, value, ts | `(device, characteristic, ts)` |
| `violations` | `id` identity | device, characteristic, rule, value, ts | `(device, characteristic, ts)`, `(ts)`, `rule BETWEEN 1 AND 4` |
| `alerts` | `id` identity | violation_id (unique FK to `violations`), device, characteristic, rule, severity, value, raised_at, state, acknowledged_by, acknowledged_at, note | `(state, raised_at)`, `(raised_at DESC, id DESC)`, `(device, raised_at)`, unique `violation_id`, `rule BETWEEN 1 AND 4`, `severity IN ('High','Medium')`, `state IN ('Open','Acknowledged')`; PostgreSQL `xmin` is the concurrency token. `AlertAcknowledge` backfills an open alert for each existing violation. Severity is High for rule 1 and Medium for rules 2-4 (#10) |
| `spc_limits` | `(device, characteristic)` | center, sigma, ucl, lcl, mr_ucl, baseline_size, established_at | `sigma > 0` |
| `device_status` | `device` | state, last_success, last_fresh_update, consecutive_failures, updated_at | - |

Names are `varchar(100)`, matching the gateway/API name rule. Upserts of limits and device status use
`INSERT ... ON CONFLICT` with parameters; all other access is LINQ.

## Configuration (no secrets in the repository)

| Key | Default | Meaning |
|---|---|---|
| `Storage:Provider` | API `InMemory`, gateway `None` | `None`, `InMemory` or `Postgres` |
| `ConnectionStrings:ShopFloorQc` | - | Required for `Postgres`. Set with the environment variable `ConnectionStrings__ShopFloorQc` or `dotnet user-secrets`; never commit it |
| `Storage:MigrateOnStartup` | false | Apply pending migrations when the host starts (EF Core takes a migration lock, so gateway and API may both set it) |
| `Storage:QueueCapacity` | 20000 | Gateway: queued records before the oldest is dropped (counted) |
| `Storage:BatchSize` | 500 | Gateway: records per write |
| `Storage:FlushIntervalMs` | 1000 | Gateway: flush period |
| `Storage:StatusIntervalMs` | 5000 | Gateway: device status write period |
| `Storage:MaxWriteAttempts` | 5 | Gateway: attempts per batch (exponential backoff from 250 ms) before it is dropped and counted |

```bash
# Development: user-secrets (stored outside the repository)
dotnet user-secrets --project src/ShopFloorQc.Api set "ConnectionStrings:ShopFloorQc" "Host=localhost;Database=shopfloorqc;Username=shopfloorqc;Password=<your local password>"
dotnet user-secrets --project src/ShopFloorQc.Gateway set "ConnectionStrings:ShopFloorQc" "Host=localhost;Database=shopfloorqc;Username=shopfloorqc;Password=<your local password>"

# Apply the schema (or set Storage__MigrateOnStartup=true)
dotnet tool restore
ConnectionStrings__ShopFloorQc="Host=localhost;Database=shopfloorqc;Username=shopfloorqc;Password=<...>" \
  dotnet ef database update --project src/ShopFloorQc.Storage.Postgres

# Run both hosts against the database
Storage__Provider=Postgres dotnet run --project src/ShopFloorQc.Gateway
Storage__Provider=Postgres dotnet run --project src/ShopFloorQc.Api
```

For a reviewed deployment, generate the SQL instead of migrating from the app:
`dotnet ef migrations script --idempotent --project src/ShopFloorQc.Storage.Postgres`.

### `AlertAcknowledge` (#16)

Apply this migration together with the gateway (and API) that writes the alert in the same transaction as the
violation. An older gateway running against the new schema can still insert a `violations` row and will not create a
matching alert. The backfill (`INSERT … SELECT … WHERE NOT EXISTS`) is idempotent and can be re-run by hand as a
reconcile step if that happens. Stop or upgrade the gateway before or at the same time as the migration.

The migration runs in one transaction. It takes about 6 s per 500,000 existing rows in total (about 5.9-6.1 s
measured on PostgreSQL 17). Creating `alerts` with a foreign key takes `SHARE ROW EXCLUSIVE` on `violations`, which
blocks concurrent violation inserts for the whole migration, not only the backfill. Reads are not blocked. The two
list indexes (`raised_at DESC, id DESC` and `(device, raised_at)`) are created in the same transaction, before the
backfill, so they add about 1-1.8 s of that (building them after the backfill would take about 0.5 s). That timing is documented here rather than changing the shipped
`AlertAcknowledge` migration: the migration is already on `main`, and editing `Up()` would not re-run on databases
that have already applied it. A follow-up migration that dropped and recreated the indexes would not remove the
index-build time from first-time applies of `AlertAcknowledge`, so it is not justified.

A local development database that applied an earlier revision of `AlertAcknowledge` (the first review builds of #59,
before the two list indexes were added to the same migration file) already has that migration id in
`__EFMigrationsHistory` but is missing `ix_alerts_raised_at_id` and `ix_alerts_device_raised_at`.
`dotnet ef database update` is a no-op in that case. Re-migrate by dropping down to `InitialSchema` and migrating
up again, or by dropping and recreating the database. Migrating a development database down and then up again
deletes existing acknowledgements.

The unique `violation_id` foreign key is `ON DELETE RESTRICT`, so a later retention job that deletes old violations
(#42) must delete or reassign the related alerts first. PostgreSQL integration tests assert the restriction: inserting
an alert with an unknown `violation_id`, or deleting a referenced `violations` row, fails with `23503`, and
`pg_constraint.confdeltype` for `FK_alerts_violations_violation_id` is `r` (`RESTRICT`).

Use a least-privilege database role for the hosts (DML on these five tables; DDL only for the role that runs migrations); tracked in #43.

## Gateway write path

`SpcMonitorService` queues each measurement, each newly frozen baseline and each rule violation into a bounded
`PersistenceBuffer` without blocking. `PersistenceService` flushes batches every `FlushIntervalMs` and writes device
status snapshots every `StatusIntervalMs`. A failed batch is retried with backoff and then dropped; drops and write
errors are counted (`shopfloorqc.gateway.persistence.dropped`, `shopfloorqc.gateway.persistence.write_errors`) and the
`persistence` health check is Degraded while writes fail. Writing a violation also inserts its open alert in the same transaction. A database outage never stops polling or SPC. On shutdown a
final flush runs for up to 5 s.

## Tests

`tests/ShopFloorQc.Storage.Tests`:
- the same store contract runs against `InMemoryQcStore` and PostgreSQL;
- migrations on an empty database (idempotent), check constraints, name length, hostile names through the raw-SQL upserts;
- the model has no changes missing from migrations (no database needed);
- the API host with `Storage:Provider=Postgres`: reads, `MigrateOnStartup`, and 503 without connection details when the database is unreachable;
- gateway SPC monitor -> persistence -> PostgreSQL -> API end to end.

PostgreSQL tests need `SHOPFLOORQC_TEST_POSTGRES`, an admin connection string to a throwaway server. Each test creates
and drops its own database. Without it they are skipped, except when `SHOPFLOORQC_REQUIRE_POSTGRES=1`, which CI sets in the
`PostgreSQL integration` job. That job runs against a `postgres:17.12-alpine3.24` service container pinned by digest.

Not yet included: retention or partitioning of `measurements`/`violations` (#42), and a least-privilege role setup script (#43).
