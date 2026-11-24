# Web API

`src/ShopFloorQc.Api` is a read-only ASP.NET Core (.NET 10) minimal API over the QC store (`IQcStore`). The gateway
writes measurements, frozen limits, violations and device status into the store. Until the EF Core provider
(#11) is wired in, the API uses an in-process `InMemoryQcStore`, so it shows data only in tests or when the store is
filled in the same process.

Base path `/api/v1`. JSON, camelCase, timestamps ISO 8601 (UTC). Errors are RFC 9457 problem details
(`application/problem+json`); validation errors carry an `errors` object keyed by parameter.

| Method | Path | Query | Returns |
|---|---|---|---|
| GET | `/api/v1/devices` | - | Devices with last status (`Connected`, `Failing`, `Unknown`, ...) and their characteristics |
| GET | `/api/v1/devices/{device}/characteristics` | - | Characteristics with measurement count and last timestamp; 404 for an unknown device |
| GET | `/api/v1/devices/{device}/characteristics/{characteristic}/measurements` | `from`, `to` (ISO 8601; `from` inclusive, `to` exclusive), `limit` (1-5000, default 500) | Most recent measurements in the window, oldest first |
| GET | `/api/v1/devices/{device}/characteristics/{characteristic}/chart` | same, `limit` default 200 | Individuals chart: limits (`frozen` from the gateway, else `provisional` from the oldest `Api:BaselineSize` points), points with moving range and Western Electric rule hits, status `in-control` / `out-of-control` / `baseline-pending` |
| GET | `/api/v1/violations` | `device`, `characteristic` (requires `device`), `from`, `to`, `limit` (1-1000, default 100) | Stored rule violations, newest first |
| GET | `/health` | - | Readiness (store ping): `Healthy` 200 / `Unhealthy` 503, status text only |
| GET | `/health/live` | - | Liveness: 200 while the process runs |
| GET | `/openapi/v1.json` | - | OpenAPI 3 document; only in Development or with `Api:ExposeOpenApi=true` |

Names in routes and filters must match `^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$`. The gateway enforces the same rule
on device and characteristic names at start-up.

Provisional limits are computed from the same points they are tested against. They are a hint while the
gateway has not frozen a baseline yet, not a Phase II test.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Urls` | `http://127.0.0.1:5080` | Listen address. Loopback by default; the API has no authentication yet (M5 #20) |
| `AllowedHosts` | `localhost;127.0.0.1` | Host header filter |
| `Api:BaselineSize` | 25 | Points used for provisional limits (match the gateway's `SpcBaselineSize`) |
| `Api:ExposeOpenApi` | false (true in `appsettings.Development.json`) | Serve `/openapi/v1.json` |

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ShopFloorQc.Api
curl http://127.0.0.1:5080/health
curl http://127.0.0.1:5080/openapi/v1.json
```

Not yet included: SignalR live stream (rest of #12), authentication/authorization (#20), CORS allow-list, CSP/HSTS (#21),
rate limiting.
