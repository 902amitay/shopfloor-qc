# Web API

`src/ShopFloorQc.Api` is a read-only ASP.NET Core (.NET 10) minimal API over the QC store (`IQcStore`). The gateway
writes measurements, frozen limits, violations and device status into the store. With `Storage:Provider=Postgres`
the API reads the PostgreSQL database the gateway writes ([STORAGE.md](STORAGE.md)). The default is an in-process
`InMemoryQcStore`, which only has data in tests.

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

Names in routes and filters must match `^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z` (`\z`, so a trailing newline is rejected). The gateway enforces the same rule
on device and characteristic names at start-up.

Provisional limits are computed from the same points they are tested against. They are a hint while the
gateway has not frozen a baseline yet, not a Phase II test.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Urls` | `http://127.0.0.1:5080` | Listen address. Loopback by default; the API has no authentication yet (M5 #20) |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | Host header filter |
| `Api:BaselineSize` | 25 | Points used for provisional limits (match the gateway's `SpcBaselineSize`) |
| `Api:AllowRemoteAccess` | false | Unless this is true: (1) start-up fails when `Urls`, any `Kestrel:Endpoints:*:Url` (appsettings, env such as `Kestrel__Endpoints__Http__Url`, or command line such as `--Kestrel:Endpoints:Http:Url`) is not loopback (a hostname other than `localhost` counts as all interfaces), when `HTTP_PORTS`/`HTTPS_PORTS` is set, or when `AllowedHosts` is missing or not loopback-only (e.g. `*`, `0.0.0.0`, `+`); (2) after the server starts, the addresses it actually bound are checked and any non-loopback address stops the host with exit code 3; requests are aborted until that check has passed. Set it only on a trusted network until authentication lands |
| `Api:ExposeOpenApi` | false (true in `appsettings.Development.json`) | Serve `/openapi/v1.json` |

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ShopFloorQc.Api
curl http://127.0.0.1:5080/health
curl http://127.0.0.1:5080/openapi/v1.json
```

Responses carry `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer` and
`Cache-Control: no-store` (also on 500 and on rejected Host headers); Kestrel's `Server` header is off. A request with a
Host header outside `AllowedHosts` gets 400 problem details.

Not yet included: SignalR live stream (rest of #12), authentication/authorization (#20), CORS allow-list, CSP/HSTS (#21),
rate limiting (follow-up, not tracked in an issue yet).
