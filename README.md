# ShopFloor QC

Manufacturing quality-inspection platform: a multi-threaded **Modbus TCP gateway** that polls shop-floor devices, a **.NET statistical process control (SPC) library**, and a **React dashboard** for capability and control-chart status.

> **Status:** initial skeleton (MVP in progress). Not production-ready. See [docs/ROADMAP.md](docs/ROADMAP.md).
>
> **License:** MIT (see [LICENSE](LICENSE)). The repository is private; any public release requires the owner's approval.

## Scope

| Component | Path | What it does today |
|---|---|---|
| SPC library | `src/ShopFloorQc.Spc` | Mean / sample std-dev / range, X-bar/R control limits (n = 2..10), individuals (I-MR) limits, Cp/Cpk, Western Electric rules 1-4 |
| Gateway | `src/ShopFloorQc.Gateway` | .NET 10 worker: one polling task per device (FluentModbus TCP client, async connect with timeouts), bounded `Channel<T>` with a dropped-measurement counter, a single SPC consumer with frozen baseline limits, exponential backoff, fault isolation per device, validated configuration |
| Simulator | `tools/ModbusSimulator` | Modbus TCP slave (FluentModbus server) with normally distributed measurements; used by integration tests and local dev |
| Dashboard | `dashboard/` | React + Vite + TypeScript; capability table on demo data (live data in a later milestone) |
| Tests | `tests/` | xUnit unit tests (SPC, gateway services) and gateway <-> simulator integration tests over real loopback TCP; Vitest for the dashboard. CI runs .NET on Linux and Windows |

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
    API["ASP.NET Core Web API + SignalR<br/>(milestone M3)"]
    DB[("SQL Server / PostgreSQL<br/>EF Core (milestone M2)")]
    UI["React dashboard"]

    D1 -- "FC03 read holding registers" --> P1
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

- **One task and one Modbus client per device.** FluentModbus clients are not thread-safe, so each poller owns its client; devices are polled in parallel and a dead device only backs itself off (2x up to 30 s).
- **Back-pressure.** Pollers write to a bounded channel (`DropOldest`), so a slow consumer can never exhaust memory. Every drop is counted (`shopfloorqc.gateway.measurements.dropped` metric) and logged on the first drop and every 1000th.
- **Frozen SPC limits.** For each register the first `SpcBaselineSize` readings (default 25, minimum 8) establish individuals-chart limits (center = mean, sigma = MR-bar / 1.128). Later readings are tested against those frozen limits, so an outlier or a sustained shift cannot inflate its own sigma and hide itself. Re-baselining is planned (M2).
- **Stale readings (#30).** Polling faster than a device refreshes would feed repeated values to SPC and shrink sigma. With `UpdateCounterAddress` set, the gateway reads a device-maintained update counter in the same Modbus response and skips polls whose counter has not changed; see [docs/STALE-READINGS.md](docs/STALE-READINGS.md). The simulator exposes the counter at HR0 and the measurements at HR1..HRn.
- **Read-only by design.** The gateway only issues read function codes; there is no write path to devices.
- **Testable time.** Pollers take a `TimeProvider`.

## Quickstart

Prerequisites: .NET SDK 10.0.100 or later feature band (see `global.json`), Node.js 22.12+ or 24 (`dashboard/package.json` engines; CI uses 24).

```bash
# .NET: build and run all tests (unit + integration against an in-process simulator)
dotnet test ShopFloorQc.sln

# Run the simulator (binds 127.0.0.1:5020) and the gateway in two terminals
dotnet run --project tools/ModbusSimulator -- --port 5020 --registers 4
dotnet run --project src/ShopFloorQc.Gateway

# Dashboard
cd dashboard
npm ci
npm test
npm run dev
```

Gateway configuration lives in `src/ShopFloorQc.Gateway/appsettings.json` (section `Gateway`). Override per environment with environment variables, e.g. `Gateway__Devices__0__Host=10.0.0.15`. Do not commit real plant addresses.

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

## Roadmap

MVP (6-7 weeks): gateway hardening, SPC completeness with EF Core SQL persistence, ASP.NET Core Web API, a richer React dashboard with live data, alerting, Docker/docker-compose and security hardening. Details and the issue plan: [docs/ROADMAP.md](docs/ROADMAP.md).

## Security

Modbus TCP has no authentication or encryption. See [SECURITY.md](SECURITY.md) for the threat model summary and how to report issues.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).
