# ShopFloor QC

Manufacturing quality-inspection platform: a multi-threaded **Modbus TCP gateway** that polls shop-floor devices, a **.NET statistical process control (SPC) library**, and a **React dashboard** for capability and control-chart status.

> **Status:** initial skeleton (MVP in progress). Not production-ready. See [docs/ROADMAP.md](docs/ROADMAP.md).
>
> **License:** MIT (see [LICENSE](LICENSE)). The repository is private; any public release requires the owner's approval.

## Scope

| Component | Path | What it does today |
|---|---|---|
| SPC library | `src/ShopFloorQc.Spc` | Mean / sample std-dev / range, X-bar/R control limits (n = 2..10), individuals (I-MR) limits, Cp/Cpk, Western Electric rules 1-4 |
| Gateway | `src/ShopFloorQc.Gateway` | .NET 10 worker: one polling task per device (FluentModbus TCP client, async connect with timeouts), per-device register maps (holding FC03 / input FC04, int16 / uint16 / float32, scale + offset, named characteristics), stale-reading detection, bounded `Channel<T>`, a single SPC consumer with frozen baseline limits, capped exponential backoff, fault isolation per device, health checks and metrics, validated configuration |
| Storage contract | `src/ShopFloorQc.Storage` | `IQcStore` boundary between gateway (writer) and API (reader): measurements, frozen limits, violations, device status; in-memory implementation |
| PostgreSQL store | `src/ShopFloorQc.Storage.Postgres` | EF Core 10 + Npgsql `IQcStore`, migrations, gateway write path with bounded buffer, batching and retries ([docs/STORAGE.md](docs/STORAGE.md)) |
| Web API | `src/ShopFloorQc.Api` | Read-only ASP.NET Core minimal API: devices, characteristics, measurements, individuals-chart state with rule hits, violations; `/health` and `/health/live`; OpenAPI (dev); RFC 9457 problem details; input validation ([docs/API.md](docs/API.md)) |
| Simulator | `tools/ModbusSimulator` | Modbus TCP slave (FluentModbus server) with update counter and scenarios (steady, drift, shift, noise bursts, disconnects); used by integration tests and local dev ([docs/SIMULATOR.md](docs/SIMULATOR.md)) |
| Dashboard | `dashboard/` | React + Vite + TypeScript; capability table on demo data (live data in a later milestone) |
| Tests | `tests/` | xUnit unit tests (SPC, gateway services), gateway <-> simulator integration tests over real loopback TCP, Web API integration tests with `WebApplicationFactory`; store contract, migration and gateway -> PostgreSQL -> API tests against PostgreSQL 17; Vitest for the dashboard. CI runs .NET on Linux and Windows |

Out of scope for the MVP: writing to devices (the gateway is read-only), PLC programming, ERP/MES integration.

## Architecture

```mermaid
flowchart LR
    subgraph OT["OT network (isolated)"]
        D1["Device / PLC 1<br/>Modbus TCP"]
        D2["Device / PLC N<br/>Modbus TCP"]
        SIM["ModbusSimulator<br/>(dev / CI)"]
    end

    subgraph GW["ShopFloorQc.Gateway (.NET 10 worker)"]
        P1["DevicePoller 1<br/>(own task + client)"]
        P2["DevicePoller N"]
        CH[["Bounded Channel&lt;Measurement&gt;<br/>DropOldest"]]
        SPC["SpcMonitorService<br/>frozen baseline limits + WE rules"]
    end

    LIB["ShopFloorQc.Spc<br/>X-bar/R, I-MR, Cp/Cpk, WE 1-4"]
    API["ASP.NET Core Web API<br/>(read-only; SignalR planned)"]
    DB[("PostgreSQL<br/>EF Core + Npgsql")]
    UI["React dashboard"]

    D1 -- "FC03 holding / FC04 input registers" --> P1
    D2 --> P2
    SIM -.-> P1
    P1 --> CH
    P2 --> CH
    CH --> SPC
    SPC --> LIB
    SPC -.-> DB
    DB -.-> API
    API -.-> UI
```

Design notes:

- **One task and one Modbus client per device.** FluentModbus clients are not thread-safe, so each poller owns its client; devices are polled in parallel and a dead device only backs itself off (poll interval, doubling up to `MaxBackoffMs`, default 30 s). The connection is dropped after any error and re-established on the next attempt.
- **Register maps.** Each device lists its characteristics (name, area, address, data type, scale, offset). Adjacent registers of the same area are merged into one request (max 125 registers); gaps are never bridged because devices often reject unmapped addresses. Without a map the legacy `StartAddress`/`RegisterCount`/`Scale` block of int16 holding registers is used (characteristics `HR{address}`). SPC state is kept per (device, characteristic).
- **Back-pressure.** Pollers write to a bounded channel (`DropOldest`), so a slow consumer can never exhaust memory. Every drop is counted (`shopfloorqc.gateway.measurements.dropped` metric) and logged on the first drop and every 1000th.
- **Frozen SPC limits.** For each register the first `SpcBaselineSize` readings (default 25, minimum 8) establish individuals-chart limits (center = mean, sigma = MR-bar / 1.128). Later readings are tested against those frozen limits, so an outlier or a sustained shift cannot inflate its own sigma and hide itself. Re-baselining is planned (M2).
- **Stale readings (#30).** Polling faster than a device refreshes would feed repeated values to SPC and shrink sigma. With `UpdateCounterAddress` set, the gateway reads a device-maintained update counter in the same Modbus response and skips polls whose counter has not changed; see [docs/STALE-READINGS.md](docs/STALE-READINGS.md). The simulator exposes the counter at HR0 and the measurements at HR1..HRn.
- **Read-only by design.** The gateway only issues read function codes; there is no write path to devices.
- **Health and metrics.** Health checks `devices` (fresh data within `StaleAfterMs`, default max(5 polls, 10 s); Degraded when some devices are stale or failing, Unhealthy when all are) and `channel` (Degraded at 80 % fill or new drops). Status changes are logged; an HTTP `/health` endpoint arrives with the Web API (M3). Metrics on meter `ShopFloorQc.Gateway`: `poll.duration` (s, outcome ok/stale/error), `poll.errors` (error.type), `polls.stale_skipped`, `device.updates_missed`, `measurements.dropped`, `measurements.invalid`, gauges `channel.depth` and `devices.connected` (all prefixed `shopfloorqc.gateway.`).
- **Testable time.** Pollers and health checks take a `TimeProvider`; backoff is tested with `FakeTimeProvider`.

## Quickstart

Prerequisites: .NET SDK 10.0.100 or later feature band (see `global.json`), Node.js 22.12+ or 24 (`dashboard/package.json` engines; CI uses 24).

```bash
# .NET: build and run all tests (unit + integration against an in-process simulator)
dotnet test ShopFloorQc.sln

# Run the simulator (binds 127.0.0.1:5020) and the gateway in two terminals
dotnet run --project tools/ModbusSimulator -- --port 5020 --registers 4
dotnet run --project src/ShopFloorQc.Gateway

# Web API (OpenAPI at /openapi/v1.json in Development)
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ShopFloorQc.Api
curl http://127.0.0.1:5080/health

# Dashboard
cd dashboard
npm ci
npm test
npm run dev
```

### Quickstart with Docker Compose

Requires Docker with Compose v2. Runs PostgreSQL, the simulator, the gateway, the Web API and the dashboard; only the
API and the dashboard are published, and only on 127.0.0.1. Details: [docs/DOCKER.md](docs/DOCKER.md).

```bash
cp .env.example .env    # then set POSTGRES_PASSWORD (empty in the example; compose refuses to start without it)
docker compose up -d --build --wait
curl http://127.0.0.1:5080/health
curl http://127.0.0.1:5080/api/v1/devices
# dashboard: http://127.0.0.1:5173/
docker compose down -v
```

Gateway configuration lives in `src/ShopFloorQc.Gateway/appsettings.json` (section `Gateway`). A device with a register map:

```json
{
  "Name": "cmm-01", "Host": "127.0.0.1", "Port": 5020, "PollIntervalMs": 500, "MaxBackoffMs": 30000,
  "WordOrder": "HighWordFirst",
  "UpdateCounterArea": "Input", "UpdateCounterAddress": 0,
  "Registers": [
    { "Characteristic": "bore-diameter-mm", "Area": "Input",   "Address": 1, "DataType": "Float32" },
    { "Characteristic": "surface-temp-c",   "Area": "Input",   "Address": 3, "DataType": "Int16", "Scale": 0.1 },
    { "Characteristic": "spindle-rpm",      "Area": "Holding", "Address": 0, "DataType": "UInt16" }
  ]
}
```

 Override per environment with environment variables, e.g. `Gateway__Devices__0__Host=10.0.0.15`. Do not commit real plant addresses.

## SPC reference

| Function | Formula |
|---|---|
| X-bar chart | CL = X̿, UCL/LCL = X̿ ± A2·R̄ |
| R chart | CL = R̄, UCL = D4·R̄, LCL = D3·R̄ |
| Sigma (within) | R̄ / d2 |
| Cp | (USL − LSL) / 6σ |
| Cpk | min(USL − μ, μ − LSL) / 3σ |
| WE rule 1 | 1 point beyond 3σ |
| WE rule 2 | 2 of 3 consecutive beyond 2σ, same side |
| WE rule 3 | 4 of 5 consecutive beyond 1σ, same side |
| WE rule 4 | 8 consecutive on one side of CL |

Constants A2, D3, D4, d2 are the standard tabulated values for n = 2..10.

## Known limitations

- The Web API is read-only and **unauthenticated** (#20); it binds to loopback by default and refuses non-loopback binds unless explicitly allowed. No rate limiting or request timeouts yet (#41).
- The SignalR live stream is not implemented (rest of #12); the dashboard still shows demo data.
- No data retention or partitioning for measurements and violations (#42).
- The hosts and the compose stack connect to PostgreSQL as the database owner; a least-privilege role is #43.
- Some gateway/simulator integration tests depend on wall-clock thresholds and occasionally fail on loaded CI runners (#44).

## Roadmap

MVP (6-7 weeks): gateway hardening, SPC completeness with EF Core SQL persistence, ASP.NET Core Web API, a richer React dashboard with live data, alerting, Docker/docker-compose and security hardening. Details and the issue plan: [docs/ROADMAP.md](docs/ROADMAP.md).

## Security

Modbus TCP has no authentication or encryption. See [SECURITY.md](SECURITY.md) for the threat model summary and how to report issues.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).
