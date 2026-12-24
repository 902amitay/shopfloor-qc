# MVP Roadmap (6-7 weeks)

Week numbers are relative to the start of the MVP. Each milestone maps to a GitHub milestone; bullet items map to issues.

| # | Milestone | Weeks | Exit criteria |
|---|---|---|---|
| M1 | Gateway | 1-2 | Multi-device polling against the simulator is stable for 1 h in CI soak; reconnect/backoff covered by tests |
| M2 | SPC + persistence | 2-3 | X-bar/R, X-bar/S, I-MR, Cp/Cpk/Pp/Ppk with reference-data tests; configurable rule sets; measurements, limits and violations persisted with EF Core (SQL Server or PostgreSQL) |
| M3 | Web API + dashboard | 3-5 | ASP.NET Core Web API over the database; richer React dashboard (history, filters, drill-down) with live updates; docker-compose dev stack |
| M4 | Alerts | 5-6 | Rule violations become alerts with acknowledge flow and a pluggable notifier |
| M5 | Hardening | 6-7 | AuthN/Z on the API, threat model reviewed, load test, production Docker images, docs and release checklist |

## Issue plan

### M1 - Gateway
- [x] Per-device register maps (address, data type int16/uint16/float32, scale, characteristic name) (#2)
- [x] Support input registers (FC04) in addition to holding registers (FC03) (#3)
- [x] Reconnect and backoff tests with a simulator that drops connections (#4)
- [x] Health checks and metrics (poll latency, error counts, channel depth) (#5; HTTP endpoint with the Web API in M3)
- [x] Simulator scenarios: drift, shift, noise bursts, disconnects (#6, docs/SIMULATOR.md)
- [x] Skip unchanged/stale readings when polling faster than the device updates (avoids zero moving ranges deflating baseline sigma) (#30, device update counter; docs/STALE-READINGS.md)

- [ ] Exit criterion still open: 1 h multi-device soak run against the simulator (not yet automated in CI)
- [x] Make gateway/simulator integration tests independent of wall-clock thresholds (#44)

### M2 - SPC + persistence
- [ ] X-bar/S and I-MR charts (#7: I-MR limits are implemented in the SPC library (`IndividualsChart`) and served by the chart API; X-bar/S is not implemented yet)
- [ ] Pp/Ppk (overall sigma) next to Cp/Cpk (within sigma)
- [x] Validate calculations against published reference datasets (#9: PR #80 added reference tests for X-bar/R limits (OSU Extension EM 9109) and I-MR limits and Cp/Cpk (NIST/SEMATECH e-Handbook))
- [ ] Configurable rule sets (Western Electric / Nelson), per characteristic
- [x] EF Core persistence of measurements, frozen limits and violations (#11: PostgreSQL via Npgsql, migrations, CI service-container integration tests instead of Testcontainers)
- [ ] Baseline management: persist frozen limits, manual re-baseline, limit history (#26)
- [ ] Measurement data retention and partitioning (#42)
- [ ] Least-privilege database role (#43)

### M3 - Web API + dashboard
- [ ] ASP.NET Core Web API (characteristics, limits, measurements, violations; OpenAPI) + SignalR live stream (#12: read-only API, chart state, /health, OpenAPI, problem details, network exposure guard done; SignalR open)
- [ ] Control chart component (X-bar/R) with rule-violation markers (#13: a live individuals and moving-range chart with center line, UCL, LCL and rule-violation markers is in the dashboard; an X-bar/R chart is not implemented)
- [x] Capability table from live data (`GET /api/v1/capability`: Cp/Cpk from the most recent stored measurements for characteristics with specification limits configured in `Capability:Specifications`)
- [ ] Device status view
- [ ] Richer dashboard: control-chart history with time-range and device/line filters, drill-down to readings
- [ ] Dashboard violations panel with live updates
- [x] docker-compose dev stack (simulator, gateway, Web API, database, dashboard) (#29: non-root digest-pinned images, CI compose smoke test)

### M4 - Alerts
- [x] Alert model (rule, characteristic, severity, ack state) and acknowledge API (#16: `GET /api/v1/alerts`, `POST /api/v1/alerts/{id}/acknowledge`; dashboard list in #17)
- [x] Alert list and acknowledge flow in the dashboard (#17: filters, polling, acknowledge with note for QualityEngineer/Admin; push updates wait for #12)
- [ ] Pluggable notifier interface (webhook first)
- [ ] De-duplication and rate limiting of alerts

### M5 - Hardening
- [ ] Authentication and role-based authorization for API and dashboard (#20: API JWT and dashboard same-origin session/CSRF done; OIDC sign-in still open)
- [ ] Security headers (CSP, HSTS), CORS allow-list (#21)
- [x] API rate limiting and request timeouts (#41)
- [ ] Input plausibility checks for Modbus values
- [ ] Load test: 50 devices x 10 registers at 1 Hz
- [ ] Production Docker images (non-root, pinned base images) and deployment docs; release checklist
