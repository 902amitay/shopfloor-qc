# MVP Roadmap (6-7 weeks)

Week numbers are relative to the start of the MVP. Each milestone maps to a GitHub milestone; bullet items map to issues.

| # | Milestone | Weeks | Exit criteria |
|---|---|---|---|
| M1 | Gateway | 1-2 | Multi-device polling against the simulator is stable for 1 h in CI soak; reconnect/backoff covered by tests |
| M2 | SPC | 2-3 | X-bar/R, X-bar/S, I-MR, Cp/Cpk/Pp/Ppk with reference-data tests; rules 1-4 plus configurable rule sets |
| M3 | Dashboard | 3-5 | Live control charts and capability table fed by the gateway API |
| M4 | Alerts | 5-6 | Rule violations become alerts with acknowledge flow and a pluggable notifier |
| M5 | Hardening | 6-7 | AuthN/Z on the API, threat model reviewed, load test, docs and release checklist |

## Issue plan

### M1 - Gateway
- [ ] Per-device register maps (address, data type int16/uint16/float32, scale, characteristic name)
- [ ] Support input registers (FC04) in addition to holding registers (FC03)
- [ ] Reconnect and backoff tests with a simulator that drops connections
- [ ] Health checks and metrics (poll latency, error counts, channel depth)
- [ ] Simulator scenarios: drift, shift, noise bursts, disconnects

### M2 - SPC
- [ ] X-bar/S and I-MR charts
- [ ] Pp/Ppk (overall sigma) next to Cp/Cpk (within sigma)
- [ ] Validate calculations against published reference datasets
- [ ] Configurable rule sets (Western Electric / Nelson), per characteristic
- [ ] Persistence of measurements and limits (SQLite for dev, PostgreSQL option)

### M3 - Dashboard
- [ ] Gateway REST API (characteristics, limits, latest points) + SignalR live stream
- [ ] Control chart component (X-bar/R) with rule-violation markers
- [ ] Capability table from live data
- [ ] Device status view

### M4 - Alerts
- [ ] Alert model (rule, characteristic, severity, ack state)
- [ ] Alert list and acknowledge flow in the dashboard
- [ ] Pluggable notifier interface (webhook first)
- [ ] De-duplication and rate limiting of alerts

### M5 - Hardening
- [ ] Authentication and role-based authorization for API and dashboard
- [ ] Security headers (CSP, HSTS), CORS allow-list
- [ ] Input plausibility checks for Modbus values
- [ ] Load test: 50 devices x 10 registers at 1 Hz
- [ ] Container images and deployment docs; release checklist (requires owner approval)
