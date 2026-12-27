<div align="center">

# ShopFloor QC

**Real-time statistical process control for the shop floor: from Modbus TCP registers to control charts.**

[![CI](https://github.com/902amitay/shopfloor-qc/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/902amitay/shopfloor-qc/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](global.json)
[![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql&logoColor=white)](compose.yaml)
[![React 19](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=black)](dashboard/package.json)
[![Good first issues](https://img.shields.io/github/issues/902amitay/shopfloor-qc/good%20first%20issue?label=good%20first%20issues&color=7057ff)](https://github.com/902amitay/shopfloor-qc/labels/good%20first%20issue)

[Features](#features) ·
[Architecture](#architecture) ·
[Quick start](#quick-start) ·
[SPC library](#using-the-spc-library) ·
[Configuration](#configuration) ·
[Security](#security) ·
[Roadmap](#roadmap)

</div>

---

ShopFloor QC is a manufacturing quality-inspection platform. A multi-device **Modbus TCP gateway** polls PLCs and
measuring stations, a **.NET SPC library** evaluates every reading against frozen control limits and the Western
Electric rules, **PostgreSQL** stores measurements, limits and rule violations, and an **ASP.NET Core Web API** serves
chart state to a **React dashboard**.

## Dashboard

The dashboard after signing in, running against the local docker-compose stack (simulator, gateway, PostgreSQL, API).
The alerts list is filtered to the 8 newest alerts:

![ShopFloor QC dashboard: live individuals and moving-range control chart, the alerts list with live alerts raised by the simulator, and the capability table](docs/images/dashboard-overview.png)

The control chart shows the latest measurements of one device and characteristic from the API as individuals and
moving-range charts, with the center line, control limits and rule-violation markers. The device and characteristic
can be selected, and the chart refreshes every 15 seconds. The alerts list shows rule violations raised by the
gateway from simulated device readings, with filters by state, device and time range, and an acknowledge action for
the QualityEngineer and Admin roles. The process capability table below it shows live Cp and Cpk for each
characteristic that has specification limits configured in the API, computed from the most recent stored measurements.

![ShopFloor QC control chart for sim-01 HR1 with individuals and moving-range panels](docs/images/dashboard-control-chart.png)

Before signing in, the dashboard asks for a short-lived access token:

![ShopFloor QC dashboard sign-in screen](docs/images/dashboard-signin.png)

> [!NOTE]
> ShopFloor QC is pre-release (0.x) and under active development toward its MVP. The gateway is read-only by design.
> The Web API requires JWT credentials (Bearer or, when token-exchange login is enabled, an HttpOnly session cookie) with role policies ([#20](https://github.com/902amitay/shopfloor-qc/issues/20))
> and applies per-client rate limits and request timeouts ([#41](https://github.com/902amitay/shopfloor-qc/issues/41));
> keep it on loopback or a trusted network until it has been reviewed for wider exposure. See [Roadmap](#roadmap).

## Why

Process drift on a production line is cheapest to fix the moment it starts. Most plants already expose the numbers
they need (diameters, temperatures, spindle speeds) over Modbus, but the data rarely reaches an SPC chart before the
batch is finished. ShopFloor QC closes that gap: it reads the values directly from the devices, applies textbook SPC,
and flags out-of-control signals while the parts are still being made, without writing anything back to the line.

## Features

**Gateway** (`src/ShopFloorQc.Gateway`)
- One polling task and one Modbus client per device: devices are polled in parallel and a failing device never
  blocks the others.
- Per-device register maps: holding (FC03) and input (FC04) registers, `Int16` / `UInt16` / `Float32`, configurable
  word order, scale and offset, named characteristics. Adjacent registers are merged into one request (max 125).
- Capped exponential backoff with automatic reconnect, and fault isolation per device.
- Stale-reading detection through a device-maintained update counter, so polling faster than a device refreshes does
  not shrink sigma ([docs/STALE-READINGS.md](docs/STALE-READINGS.md)).
- Bounded `Channel<T>` with `DropOldest` back-pressure; every dropped reading is counted.
- Health checks (`devices`, `channel`) and `System.Diagnostics.Metrics` instruments on the `ShopFloorQc.Gateway`
  meter (OpenTelemetry-compatible).
- Validated configuration: invalid settings fail fast at start-up.

**SPC library** (`src/ShopFloorQc.Spc`)
- X-bar/R control limits (n = 2..10) and individuals (I-MR) limits.
- Process capability Cp / Cpk.
- Western Electric rules 1-4.
- Frozen baseline limits: the first `SpcBaselineSize` readings (default 25) set the limits, so a shift cannot inflate
  its own sigma and hide itself.

**Storage** (`src/ShopFloorQc.Storage`, `src/ShopFloorQc.Storage.Postgres`)
- `IQcStore` contract shared by the gateway (writer) and the API (reader), with in-memory and PostgreSQL
  implementations.
- EF Core 10 + Npgsql with migrations; the gateway writes through a bounded buffer with batching and retries, so
  polling never blocks on the database ([docs/STORAGE.md](docs/STORAGE.md)).

**Web API** (`src/ShopFloorQc.Api`)
- ASP.NET Core minimal API: devices, characteristics, measurements, individuals-chart state with rule hits,
  violations, and alerts with acknowledgement ([docs/API.md](docs/API.md)).
- RFC 9457 problem details, input validation, OpenAPI document, `/health` (readiness) and `/health/live` (liveness).
- Start-up network exposure guard (see [Security](#security)).

**Modbus simulator** (`tools/ModbusSimulator`)
- Modbus TCP server with `steady`, `drift`, `shift`, `noise-burst` and `disconnect` scenarios, used for local
  development and integration tests ([docs/SIMULATOR.md](docs/SIMULATOR.md)).

**Dashboard** (`dashboard/`)
- React 19 + Vite + TypeScript. Sign in with a short-lived token (same-origin HttpOnly session cookie, nothing in web
  storage), list alerts from the API with filters, acknowledge them with an optional note (`QualityEngineer` or
  `Admin` only), draw a live individuals and moving-range control chart with control limits and rule-violation
  markers for a selected device and characteristic, and show a live Cp/Cpk capability table for characteristics with
  configured specification limits.
  ([docs/DASHBOARD.md](docs/DASHBOARD.md)).

## Architecture

```mermaid
flowchart LR
    subgraph OT["OT network (isolated)"]
        D1["PLC / gauge 1<br/>Modbus TCP"]
        DN["PLC / gauge N<br/>Modbus TCP"]
        SIM["ModbusSimulator<br/>(dev / CI)"]
    end

    subgraph GW["ShopFloorQc.Gateway (.NET 10 worker)"]
        P["DevicePoller<br/>one task + client per device"]
        CH[["Bounded Channel&lt;Measurement&gt;<br/>DropOldest"]]
        SPC["SpcMonitorService<br/>frozen limits + WE rules"]
        BUF["Persistence buffer<br/>batching + retries"]
    end

    LIB["ShopFloorQc.Spc"]
    DB[("PostgreSQL 17<br/>EF Core + Npgsql")]
    API["ShopFloorQc.Api<br/>ASP.NET Core, read-only"]
    UI["React dashboard"]

    D1 -- "FC03 / FC04 reads" --> P
    DN --> P
    SIM -.-> P
    P --> CH --> SPC
    SPC --- LIB
    SPC --> BUF --> DB
    DB --> API
    API -. "live data (planned)" .-> UI
```

| Component | Path | Responsibility |
|---|---|---|
| Gateway | `src/ShopFloorQc.Gateway` | Polls devices, evaluates SPC, writes measurements, limits, violations (and their alerts) and device status |
| SPC library | `src/ShopFloorQc.Spc` | Pure, dependency-free statistics: control limits, capability, rules |
| Storage contract | `src/ShopFloorQc.Storage` | `IQcStore` boundary and in-memory implementation |
| PostgreSQL store | `src/ShopFloorQc.Storage.Postgres` | EF Core `DbContext`, migrations, `IQcStore` over Npgsql |
| Web API | `src/ShopFloorQc.Api` | Read-only HTTP API over the store |
| Simulator | `tools/ModbusSimulator` | Modbus TCP device with fault and process scenarios |
| Dashboard | `dashboard/` | React UI |

Design notes:

- **Read-only by design.** The gateway only issues read function codes; there is no write path to devices.
- **Frozen limits.** Limits are computed once from the baseline (center = mean, sigma = MR-bar / 1.128) and later
  readings are tested against them, which is how SPC is applied on a real line.
- **Testable time.** Pollers, health checks and the Modbus reader timeout take a `TimeProvider`; backoff is tested with
  `FakeTimeProvider`, and the simulator integration tests step a fake clock while the socket I/O stays real.

## Tech stack

| Area | Technology |
|---|---|
| Runtime | .NET 10 (C#, nullable enabled, warnings as errors, recommended analyzers) |
| Industrial protocol | [FluentModbus](https://github.com/Apollo3zehn/FluentModbus) (Modbus TCP client and server) |
| Web | ASP.NET Core minimal APIs, `Microsoft.AspNetCore.OpenApi`, health checks |
| Data | PostgreSQL 17, Entity Framework Core 10, Npgsql |
| Frontend | React 19, Vite, TypeScript, Vitest, oxlint |
| Testing | xUnit, `WebApplicationFactory`, `FakeTimeProvider`, real loopback TCP against the simulator |
| Delivery | Docker multi-stage images, Docker Compose, GitHub Actions, Dependabot, gitleaks |

## Quick start

### Docker Compose (full stack)

Requires Docker with Compose v2. Starts PostgreSQL, the simulator, the gateway, the Web API and the dashboard.
Only the API and the dashboard are published, and only on `127.0.0.1`.

```bash
git clone https://github.com/902amitay/shopfloor-qc.git
cd shopfloor-qc

cp .env.example .env
# Set POSTGRES_PASSWORD (e.g. `openssl rand -hex 24`) and API_JWT_SIGNING_KEY (e.g. `openssl rand -base64 32`) in .env.
# Both are intentionally empty in the example and compose refuses to start without them.

docker compose up -d --build --wait

curl http://127.0.0.1:5080/health
curl -H "Authorization: Bearer $(tools/dev-token.sh Viewer 15)" http://127.0.0.1:5080/api/v1/devices
# Same-origin session through the dashboard proxy (HttpOnly cookie + CSRF):
# curl -c - -H "Origin: http://127.0.0.1:5173" -H "Content-Type: application/json" \
#   --data "{\"token\":\"$(tools/dev-token.sh Viewer 15)\"}" http://127.0.0.1:5173/api/v1/session
# Dashboard: http://127.0.0.1:5173/ - sign in by pasting a token, e.g. the output of
#   tools/dev-token.sh QualityEngineer 15   (a Viewer token lists alerts but cannot acknowledge)

docker compose down -v
```

The simulator runs the `shift` scenario (the shift starts after 120 samples), so the `sim-01` device is expected
to go out of control; rule violations appear at `/api/v1/violations`. Details: [docs/DOCKER.md](docs/DOCKER.md).

### Local development

Prerequisites: [.NET SDK 10.0.100](https://dotnet.microsoft.com/download/dotnet/10.0) or a later feature band
(see `global.json`) and Node.js 22.12+ or 24.

```bash
# Build and run all .NET tests (unit + integration against an in-process simulator)
dotnet test ShopFloorQc.sln

# Simulator (binds 127.0.0.1:5020) and gateway, in two terminals
dotnet run --project tools/ModbusSimulator -- --port 5020 --registers 4
dotnet run --project src/ShopFloorQc.Gateway

# Web API (OpenAPI document at /openapi/v1.json in Development)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ShopFloorQc.Api
curl http://127.0.0.1:5080/health   # anonymous; every /api/v1 route needs a JWT

# Dashboard
cd dashboard
npm ci
npm run dev
```

`/health` is anonymous, but every `/api/v1` route requires a signed JWT. The quickest way to try the authenticated API
is the Docker Compose stack above together with `tools/dev-token.sh`; to run the API from source, configure token
validation as described in [Configuration](#configuration) and [docs/API.md](docs/API.md).

By default the API uses the in-memory store and the gateway does not persist. To run both against PostgreSQL, set
the connection string with user-secrets or the environment and select the provider:

```bash
dotnet tool restore
ConnectionStrings__ShopFloorQc="Host=localhost;Database=shopfloorqc;Username=shopfloorqc;Password=<...>" \
  dotnet ef database update --project src/ShopFloorQc.Storage.Postgres

Storage__Provider=Postgres dotnet run --project src/ShopFloorQc.Gateway
Storage__Provider=Postgres dotnet run --project src/ShopFloorQc.Api
```

### Tests

| Suite | Command | Notes |
|---|---|---|
| .NET (all) | `dotnet test ShopFloorQc.sln` | SPC, gateway, API, storage and gateway-to-simulator integration tests |
| PostgreSQL | `SHOPFLOORQC_TEST_POSTGRES="<admin connection string>" dotnet test ShopFloorQc.sln` | Each test creates and drops its own database; skipped when the variable is unset |
| Dashboard | `cd dashboard && npm ci && npm run lint && npm test && npm run build` | oxlint, Vitest, TypeScript build |

CI runs the .NET suite on Ubuntu and Windows, the PostgreSQL suite against a PostgreSQL 17 service container, the
gateway/simulator integration tests a second time under a capped thread pool (to catch blocking calls that only
deadlock when the pool is starved), the dashboard checks, a Docker Compose smoke test of the full stack, and a
gitleaks secret scan.

## Using the SPC library

`src/ShopFloorQc.Spc` has no dependencies beyond the .NET runtime, so it can be used on its own, without the gateway,
the API or a database. It is not published to NuGet yet; reference the project directly:

```bash
dotnet add <your-project> reference path/to/shopfloor-qc/src/ShopFloorQc.Spc/ShopFloorQc.Spc.csproj
```

```csharp
using ShopFloorQc.Spc;

// Phase I: readings from a stable period (bore diameter, mm) set the control limits.
double[] baseline =
[
    25.01, 24.99, 25.00, 25.02, 24.98, 25.00, 25.01, 24.99, 25.00, 25.01,
    24.99, 25.02, 25.00, 24.98, 25.01, 25.00, 24.99, 25.01, 25.00, 24.99,
];
var limits = IndividualsChart.Compute(baseline);   // I-MR: sigma = MR-bar / 1.128
Console.WriteLine($"CL={limits.Center:F3} UCL={limits.Ucl:F3} LCL={limits.Lcl:F3}");
// CL=25.000 UCL=25.048 LCL=24.952

// Phase II: test new readings against the frozen limits with Western Electric rules 1-4.
double[] readings = [25.00, 25.01, 24.99, 25.00, 25.09, 25.00];
foreach (var v in WesternElectricRules.Evaluate(readings, limits.Center, limits.Sigma))
{
    Console.WriteLine($"{v.Rule} at reading #{v.Index}");
}
// Rule1BeyondThreeSigma at reading #4

// Process capability against the specification limits 24.90 .. 25.10 mm.
var capability = Capability.Compute(limits.Center, limits.Sigma, lsl: 24.90, usl: 25.10);
Console.WriteLine($"Cp={capability.Cp:F2} Cpk={capability.Cpk:F2}");
// Cp=2.10 Cpk=2.10

// X-bar/R limits from rational subgroups (n = 2..10).
double[][] subgroups = [[25.01, 24.99, 25.00], [25.02, 24.98, 25.00], [25.01, 24.99, 25.00], [25.00, 25.01, 24.99]];
var xbar = XbarRChart.Compute(subgroups);
Console.WriteLine($"X-bar UCL={xbar.XbarUcl:F3} LCL={xbar.XbarLcl:F3} R-UCL={xbar.RUcl:F3}");
// X-bar UCL=25.026 LCL=24.974 R-UCL=0.064
```

The API surface is `IndividualsChart`, `XbarRChart`, `Capability`, `WesternElectricRules`, `ControlChartConstants` and
`Statistics`. Every public member has XML documentation. The gateway's `SpcMonitorService` is a complete example of the
frozen-baseline workflow.

## Configuration

All settings use standard .NET configuration: `appsettings.json`, environment variables (`__` as the section
separator), or user-secrets. Never commit connection strings or real plant addresses.

**Gateway** (section `Gateway`, `src/ShopFloorQc.Gateway/appsettings.json`)

| Setting | Default | Description |
|---|---|---|
| `Gateway:Devices:N:Name` | - | Device name, e.g. `press-01` (also used in API routes) |
| `Gateway:Devices:N:Host` / `Port` / `UnitId` | `127.0.0.1` / `502` / `0` | Modbus TCP endpoint |
| `Gateway:Devices:N:PollIntervalMs` | `1000` | Polling interval |
| `Gateway:Devices:N:MaxBackoffMs` | `30000` | Upper bound of the reconnect backoff |
| `Gateway:Devices:N:TimeoutMs` | `2000` | Connect and read timeout |
| `Gateway:Devices:N:Registers` | - | Register map (`Characteristic`, `Area`, `Address`, `DataType`, `Scale`, `Offset`, optional `Min` and `Max`) |
| `Gateway:Devices:N:UpdateCounterAddress` | unset | Device update counter used to skip stale readings |
| `Gateway:SpcBaselineSize` | `25` | Readings per characteristic used to freeze limits |
| `Gateway:ChannelCapacity` | `10000` | Bounded channel size |
| `Gateway:HealthFilePath` | unset | File that receives the health status (container health checks) |

Example device with a register map:

```json
{
  "Name": "cmm-01", "Host": "127.0.0.1", "Port": 5020, "PollIntervalMs": 500,
  "UpdateCounterArea": "Input", "UpdateCounterAddress": 0,
  "Registers": [
    { "Characteristic": "bore-diameter-mm", "Area": "Input",   "Address": 1, "DataType": "Float32" },
    { "Characteristic": "surface-temp-c",   "Area": "Input",   "Address": 3, "DataType": "Int16", "Scale": 0.1 },
    { "Characteristic": "spindle-rpm",      "Area": "Holding", "Address": 0, "DataType": "UInt16" }
  ]
}
```

Override per environment, e.g. `Gateway__Devices__0__Host=10.0.0.15`.

Optional `Min` and `Max` are inclusive plausibility bounds in engineering units after scaling and offset. Either bound may be omitted; if both are set, `Min` must be less than `Max`. Finite out-of-range values are dropped before SPC and counted by `shopfloorqc.gateway.measurements.implausible`. Warnings are limited to once per minute per characteristic.

**Storage** (section `Storage`, both hosts)

| Setting | Default | Description |
|---|---|---|
| `ConnectionStrings:ShopFloorQc` | - | PostgreSQL connection string (environment or user-secrets only) |
| `Storage:Provider` | API: `InMemory`, gateway: `None` | `None`, `InMemory` or `Postgres` |
| `Storage:MigrateOnStartup` | `false` | Apply pending EF Core migrations at start-up |
| `Storage:QueueCapacity` / `BatchSize` / `FlushIntervalMs` | `20000` / `500` / `1000` | Gateway write buffer |
| `Storage:MaxWriteAttempts` | `5` | Write attempts per batch before it is dropped and counted |

**Web API** (section `Api`)

| Setting | Default | Description |
|---|---|---|
| `Urls` | `http://127.0.0.1:5080` | Listen address |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | Accepted Host headers |
| `Api:BaselineSize` | `25` | Points used for provisional limits before the gateway stores frozen ones |
| `Api:ExposeOpenApi` | `false` | Serve `/openapi/v1.json` outside Development |
| `Api:AllowRemoteAccess` | `false` | Explicit opt-in to listen beyond loopback (see below) |
| `Api:RateLimitPermits` / `Api:RateLimitWindowSeconds` | `120` / `60` | Sliding-window rate limit per client (token issuer + subject, else remote IP) |
| `Api:RequestTimeoutSeconds` | `10` | Per-request deadline for `/api/v1`; cancels the database query and returns 504 |
| `Authentication:Schemes:Bearer:*` | - | JWT validation: `Authority`, or `ValidIssuer` + `SigningKeys`, plus `ValidAudiences` and optional `ValidAlgorithms` (default HS256 with keys, RS256 with an authority); environment or user-secrets only. Outside Development the API refuses to start without it ([docs/API.md](docs/API.md)) |
| `Authentication:Session:*` | login off; 15-minute session lifetime; Secure cookies outside Development; `SameSite=Strict` | Dashboard same-origin session: token-exchange login (`AllowSessionLogin`), `LifetimeMinutes` (1–15), cookie Secure flag (`CookieSecure=false` only in Development or the compose `Demo` environment with `AllowInsecureCookies`). See [docs/API.md](docs/API.md) |
| `Authentication:RoleClaimType` | `role` | Single JWT claim type used for roles on Bearer, cookie and login. It must be a dedicated role claim. Set `roles` for Entra ID. The value is trimmed, then must be a simple claim name (not a URI) and must not be a reserved identity, protocol or registered JWT claim (`sub`, `iss`, `aud`, `exp`, `nbf`, `iat`, `jti`, `name`, `nameid`, `unique_name`, `email`, `scope`, `scp`, or the ClaimTypes URIs for name, name identifier, email, and `http://schemas.microsoft.com/identity/claims/scope`; compared case-insensitively). See [docs/API.md](docs/API.md) |

**Docker Compose** (`.env`, from `.env.example`): `POSTGRES_USER`, `POSTGRES_DB`, `POSTGRES_PASSWORD` (required),
`API_JWT_ISSUER`, `API_JWT_AUDIENCE`, `API_JWT_SIGNING_KEY` (required), `API_PORT` (default `5080`),
`DASHBOARD_PORT` (default `5173`).

## API overview

| Method | Path | Description |
|---|---|---|
| GET | `/api/v1/devices` | Devices with last status and their characteristics |
| GET | `/api/v1/devices/{device}/characteristics` | Characteristics with measurement count and last timestamp |
| GET | `/api/v1/devices/{device}/characteristics/{characteristic}/measurements` | Measurements in a time window (`from`, `to`, `limit`) |
| GET | `/api/v1/devices/{device}/characteristics/{characteristic}/chart` | Individuals chart: limits, points, moving ranges, rule hits, status |
| GET | `/api/v1/violations` | Stored rule violations, newest first |
| GET | `/api/v1/alerts` | Alerts from rule violations, newest first (`state`, `device`, `from`, `to`, `limit`) |
| POST | `/api/v1/alerts/{id}/acknowledge` | Acknowledge an alert (`QualityEngineer` or `Admin`; optional `note`) |
| POST | `/api/v1/session` | Exchange a JWT for a short-lived (≤15 min) HttpOnly session cookie (disabled unless configured) |
| POST | `/api/v1/session/logout` | Clear the session cookie (does not revoke the token) |
| GET | `/api/v1/session` | Session status and, with a session cookie, the CSRF token (the JWT is never in the response) |
| GET | `/health`, `/health/live` | Readiness and liveness (anonymous, status only) |

Every `/api/v1` QC read endpoint requires a JWT with a read role (`Viewer`, `QualityEngineer` or `Admin`), as a Bearer
header or, when token-exchange login is enabled, an HttpOnly session cookie. Acknowledging an alert requires `QualityEngineer` or `Admin`; cookie-authenticated
mutations also need a CSRF token and an allowed Origin. Missing or invalid tokens get 401, valid tokens without a read
role get 403, both as problem details. Clients over the rate limit get 429 with `Retry-After`; requests that exceed the
timeout get 504.

Full reference with parameters and error responses: [docs/API.md](docs/API.md).

## Security

- **Authentication.** JWT credentials (Bearer header or HttpOnly `SameSite=Strict` session cookie) with Viewer /
  QualityEngineer / Admin role policies (the role is read from exactly one claim, `Authentication:RoleClaimType`, default `role`; set `roles` for Entra ID); CSRF on cookie-authenticated mutations, bound to the session token; the
  API fails closed (refuses to start outside Development) without token-validation settings, and no signing key is
  committed. Session tokens last at most 15 minutes. Logout clears the cookies but does not revoke issued tokens;
  they stay valid until expiry. Token-exchange login is off unless explicitly configured, and cookie authentication is off with it (a leftover session cookie does not authenticate). Non-Secure session
  cookies are allowed only in Development or the local compose `Demo` stack (`AllowInsecureCookies`); Production
  and Staging refuse to start with `CookieSecure=false`. OIDC is still open in #20; token revocation is [#64](https://github.com/902amitay/shopfloor-qc/issues/64).
- **Role claim type.** `Authentication:RoleClaimType` (env `Authentication__RoleClaimType`) selects the single JWT claim that carries `Viewer` / `QualityEngineer` / `Admin`. It must be a dedicated role claim. The default is `role`. Set `roles` for Entra ID access tokens. The same type is used for Bearer, the session cookie and login. The configured value is trimmed before it is used and validated. A URI or other non-simple name is rejected at start-up, as is a reserved identity, protocol or registered JWT claim name (`sub`, `iss`, `aud`, `exp`, `nbf`, `iat`, `jti`, `name`, `nameid`, `unique_name`, `email`, `scope`, `scp`, and the ClaimTypes URIs for name, name identifier, email, and `http://schemas.microsoft.com/identity/claims/scope`), compared case-insensitively. Those URIs are also refused by the simple-name rule.
- **Rate limiting and timeouts.** Per-client sliding-window limits (429 with `Retry-After`) and per-request timeouts
  that cancel the database query (504); health endpoints are exempt.
- **Loopback by default.** The API refuses to start if any listen URL, Kestrel endpoint or `HTTP_PORTS` setting is not loopback, or if
  `AllowedHosts` is a wildcard. The addresses Kestrel actually bound are checked again after start-up.
  `Api:AllowRemoteAccess=true` is the explicit opt-in, used only inside the compose network.
- **Secrets from the environment.** Connection strings come from environment variables or user-secrets; `.env` is
  git-ignored and excluded from Docker build contexts, and compose refuses to start without a database password.
- **Hardened containers.** Digest-pinned base images, non-root runtime users (verified in CI), read-only root file
  systems, `cap_drop: [ALL]`, `no-new-privileges`, and internal-only networks for Modbus and PostgreSQL.
- **Supply chain.** Central package version pinning, lockfiles, Dependabot, vulnerable-package checks, SHA-pinned
  GitHub Actions and gitleaks on every pull request.
- **Modbus TCP has no authentication or encryption.** Keep devices on an isolated OT network segment.

The threat model and the vulnerability reporting process are in [SECURITY.md](SECURITY.md).

## Project structure

```text
shopfloor-qc/
├── src/
│   ├── ShopFloorQc.Api/               # ASP.NET Core Web API
│   ├── ShopFloorQc.Gateway/           # Modbus TCP gateway (worker service)
│   ├── ShopFloorQc.Spc/               # SPC library
│   ├── ShopFloorQc.Storage/           # IQcStore contract + in-memory store
│   └── ShopFloorQc.Storage.Postgres/  # EF Core / PostgreSQL store and migrations
├── tools/ModbusSimulator/             # Modbus TCP device simulator
├── dashboard/                         # React + Vite + TypeScript UI
├── tests/                             # xUnit unit and integration tests
├── docs/                              # API, storage, Docker, simulator, roadmap
├── compose.yaml                       # Full demo stack
└── ShopFloorQc.sln
```

## Roadmap

The full milestone plan is in [docs/ROADMAP.md](docs/ROADMAP.md). Next up:

- [ ] API authentication and role-based authorization ([#20](https://github.com/902amitay/shopfloor-qc/issues/20); API JWT and dashboard same-origin session done, OIDC sign-in still open)
- [x] API rate limiting and request timeouts ([#41](https://github.com/902amitay/shopfloor-qc/issues/41))
- [ ] Measurement data retention and partitioning ([#42](https://github.com/902amitay/shopfloor-qc/issues/42))
- [ ] Least-privilege database role ([#43](https://github.com/902amitay/shopfloor-qc/issues/43))
- [x] Deterministic gateway/simulator integration tests ([#44](https://github.com/902amitay/shopfloor-qc/issues/44))
- [ ] SignalR live stream ([#12](https://github.com/902amitay/shopfloor-qc/issues/12)) and control-chart history and filters in the dashboard ([#13](https://github.com/902amitay/shopfloor-qc/issues/13), [#27](https://github.com/902amitay/shopfloor-qc/issues/27))
- [ ] X-bar/S and I-MR charts, Pp/Ppk, configurable Western Electric / Nelson rule sets ([#7](https://github.com/902amitay/shopfloor-qc/issues/7), [#8](https://github.com/902amitay/shopfloor-qc/issues/8), [#10](https://github.com/902amitay/shopfloor-qc/issues/10))
- [x] Alert model and acknowledge API ([#16](https://github.com/902amitay/shopfloor-qc/issues/16)); [x] dashboard alert list and acknowledge ([#17](https://github.com/902amitay/shopfloor-qc/issues/17)); notifiers and de-duplication still open ([#18](https://github.com/902amitay/shopfloor-qc/issues/18), [#19](https://github.com/902amitay/shopfloor-qc/issues/19))

Out of scope for the MVP: writing to devices, PLC programming, ERP/MES integration.

## Contributing

Contributions are welcome. Please read [CONTRIBUTING.md](CONTRIBUTING.md) for the branch, test and review workflow,
and see [CHANGELOG.md](CHANGELOG.md) for notable changes.

- New here? Pick up a [good first issue](https://github.com/902amitay/shopfloor-qc/labels/good%20first%20issue) or a
  [help wanted](https://github.com/902amitay/shopfloor-qc/labels/help%20wanted) issue.
- Questions and ideas are welcome in [Discussions](https://github.com/902amitay/shopfloor-qc/discussions).
- Please follow the [Code of Conduct](CODE_OF_CONDUCT.md). Security issues: see [SECURITY.md](SECURITY.md).

## License

ShopFloor QC is licensed under the [MIT License](LICENSE).
