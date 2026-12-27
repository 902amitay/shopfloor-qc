# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project intends to use [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Optional per-characteristic engineering-unit plausibility bounds in the Modbus gateway, with a separate dropped-value metric and rate-limited warnings (#22).

## [0.1.0] - 2026-12-24

First release of ShopFloor QC. It is a pre-release (0.x) on the way to the MVP, not a stable 1.0: APIs and
configuration may still change between 0.x versions. See [docs/releases/v0.1.0.md](docs/releases/v0.1.0.md) for the
release notes.

### Added

**SPC library** (`src/ShopFloorQc.Spc`)
- Descriptive statistics, X-bar/R control limits (subgroup size 2-10), individuals (I-MR) limits from a frozen
  baseline, process capability Cp/Cpk, and Western Electric rules 1-4. No dependencies beyond the .NET runtime;
  every public member has XML documentation. Not published to NuGet; reference the project directly.
- Reference tests that check X-bar/R limits against OSU Extension EM 9109 and I-MR limits and Cp/Cpk against the
  NIST/SEMATECH e-Handbook (#80).

**Gateway** (`src/ShopFloorQc.Gateway`)
- Multi-device Modbus TCP polling worker (FluentModbus): one polling task and client per device, a bounded
  `Channel<T>` with `DropOldest` back-pressure, and an SPC monitor that freezes individuals-chart limits from the
  first `SpcBaselineSize` readings (default 25) per characteristic.
- Per-device register maps (#2): named characteristics, holding (FC03) and input (FC04, #3) registers, int16,
  uint16 and float32 with configurable word order, scale and offset; adjacent registers merged into reads of at
  most 125 registers.
- Capped exponential reconnect backoff (#4), health checks (`devices`, `channel`) and metrics (#5).
- Stale-reading detection (#30): polls whose device update counter has not changed are skipped. See
  docs/STALE-READINGS.md.
- Device and characteristic names validated against a route-safe pattern.
- PostgreSQL write path (#11): bounded buffer with batching and retries, drop counters and a `persistence` health
  check.

**Modbus simulator** (`tools/ModbusSimulator`)
- Loopback Modbus TCP simulator with `steady`, `drift`, `shift`, `noise-burst` and `disconnect` scenarios (#6) and an
  update counter for stale-reading tests.

**Storage** (`src/ShopFloorQc.Storage`, `src/ShopFloorQc.Storage.Postgres`)
- `IQcStore` contract with in-memory and PostgreSQL (EF Core 10 + Npgsql) implementations, migrations, optional
  `Storage:MigrateOnStartup`, and a `dotnet-ef` local tool manifest (#11).

**Web API** (`src/ShopFloorQc.Api`)
- Read-only minimal API (#12, partial): devices, characteristics, measurements, individuals-chart state with
  Western Electric rule hits, violations and capability; RFC 9457 problem details; OpenAPI document in Development;
  `/health` and `/health/live`.
- `GET /api/v1/capability` (#108): Cp/Cpk, mean, sample sigma, sample count and status for characteristics whose
  specification limits are configured in `Capability:Specifications`.
- Alert model and acknowledge API (#16): an open alert is created in the same transaction as each rule violation;
  `GET /api/v1/alerts` (Viewer) and `POST /api/v1/alerts/{id}/acknowledge` (QualityEngineer or Admin, optional note).
  Acknowledgement is idempotent and takes the acknowledger from the token's issuer and subject.
- JWT bearer authentication (#20) with `Viewer`, `QualityEngineer` and `Admin` role policies and a fallback policy
  that protects endpoints by default; the health endpoints and the session endpoints are anonymous. Identity is the JWT `sub` and `iss` claims only.
- Same-origin dashboard session (#20): `POST /api/v1/session` exchanges a JWT for an HttpOnly `SameSite=Strict`
  session cookie and a CSRF token bound to that session; session tokens last at most 15 minutes; cookie-authenticated
  mutations require `X-CSRF-Token` and an allowed Origin. Token-exchange login is off unless
  `Authentication:Session:AllowSessionLogin` is set.
- Per-client rate limiting (429 with `Retry-After`) and per-request timeouts (504) (#41).
- Network exposure guard: refuses non-loopback listen URLs or wildcard `AllowedHosts` unless
  `Api:AllowRemoteAccess=true`, and re-checks the bound addresses after start-up.
- Security response headers on all responses; Kestrel `Server` header off.

**Dashboard** (`dashboard/`)
- React 19 + Vite + TypeScript app with a sign-in form for a short-lived token; nothing is stored in web storage.
- Alert list and acknowledge flow (#17): filters by state, device and time range, refresh every 30 seconds, and
  acknowledge with an optional note for `QualityEngineer` and `Admin`. Rule names are shown as readable
  descriptions (#107).
- Live individuals and moving-range control chart (#104) with center line, control limits and rule-violation
  markers, for a selected device and characteristic, refreshed every 15 seconds.
- Live process capability table (#108), replacing the earlier demo data.

**Docker and CI**
- Docker Compose demo stack (#29): multi-stage, digest-pinned, non-root images for the API, gateway, simulator and
  dashboard; PostgreSQL; only the API and dashboard published, on 127.0.0.1. See docs/DOCKER.md.
- CI: .NET build and test on Ubuntu and Windows, PostgreSQL integration tests, gateway/simulator integration tests
  under a capped thread pool (#44), dashboard lint/test/build, compose smoke test, dependency audit and gitleaks;
  Dependabot for NuGet, npm, Docker, Compose and GitHub Actions.
- Community files: README, CONTRIBUTING, SECURITY, Code of Conduct, issue and pull request templates, MVP roadmap.

### Changed (breaking)

- Role claims are read from exactly one configured type (`Authentication:RoleClaimType`, default `role`; set
  `roles` for Entra ID). Tokens that carry a role only in another claim type now get 403.
- Only the JWT `sub` and `iss` claims identify the caller; `nameid` / NameIdentifier is no longer accepted.
- Modbus registers are decoded big-endian (the Modbus convention) on both the client and the simulator.
- `IRegisterReader.ReadHoldingRegistersAsync()` was replaced by `ReadRegistersAsync(area, start, count)`, and
  `Measurement` now carries `Characteristic` and `Area`.

### Changed

- `Authentication:RoleClaimType` is trimmed and validated at start-up; reserved JWT registered claim names and
  identity claims (`sub`, `iss`, `name`, `email`, `scope` and similar) are refused.
- Non-Secure session cookies are allowed only in Development, or in the local compose `Demo` environment with
  `AllowInsecureCookies=true`; Production and Staging refuse to start with that combination.
- Dashboard: the alerts table keeps rule names and the Acknowledge button readable and fits on desktop; tables
  scroll sideways on narrow screens (#103, #105). Proxy 502/503/504 responses are shown as "could not be reached"
  and polling pauses while the tab is hidden (#17 follow-up).
- EF Core packages and `dotnet-ef` aligned at 10.0.16 (#100); other dependency updates through Dependabot.
- Documentation: SPC library usage example, dashboard screenshots, and roadmap status updates.

### Fixed

- `Microsoft.Bcl.Cryptography` pinned to 10.0.16 to resolve GHSA-jhxf-6qff-p2jg (CVE-2026-128145).
- Flaky gateway/simulator integration tests (#44): the simulator stops its Modbus server on a dedicated thread
  instead of blocking a thread-pool thread, and timing-dependent tests use a fake clock.
- Review fixes from the initial skeleton: frozen baseline limits so a shift cannot inflate its own sigma, .NET 10
  target, validated device options, connect and read timeouts, and a dashboard that no longer crashes on
  zero-variation data.
