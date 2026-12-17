# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project intends to use [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- README: usage example for the SPC library; documentation of the local-development authentication requirement.
- Bug report template asks for the environment (OS, .NET SDK, Docker).
- Dashboard alert list and acknowledge flow (#17). The dashboard has a sign-in form (the token is posted once to
  `POST /api/v1/session`, cleared from the page at once, never written to web storage) and shows
  `GET /api/v1/alerts` with `state`, `device`, `from`, `to` (UTC) and `limit` filters, newest first, refreshed every
  30 seconds. Only `QualityEngineer` and `Admin` see an acknowledge button; it opens a form with an optional note
  (500 UTF-16 code units, same checks as the API) and sends `POST /api/v1/alerts/{id}/acknowledge` with the CSRF
  token. 401 returns to sign-in; 400, 403, 404, 409, 429 (with `Retry-After`) and network errors are announced in
  live regions. Notes and all server text render as plain text. No backend, CSP or proxy change; the compose smoke
  test also checks that the dashboard bundle has the alert UI and that acknowledge rejects bidi and over-long notes.
- Dashboard same-origin session (#20): nginx (compose) and the Vite dev server proxy `/api/` to the API; a
  Development (or explicitly configured) `POST /api/v1/session` exchanges a JWT for an HttpOnly `SameSite=Strict`
  session cookie, plus a CSRF cookie bound to that session (HMAC-SHA256 of a domain-separated message with an
  HKDF-derived key). The issued session token lasts at most 15 minutes (`Authentication:Session:LifetimeMinutes`,
  default 15, rejected above 15). Any JWT presented in the session cookie (not only login-issued tokens) is
  rejected if it has no `exp` or `iat`, if `exp - iat` exceeds that cap, or if `exp` is later than now plus the cap
  and the 30-second JWT clock skew; the Bearer path does not apply those extra checks. Session and Bearer both
  require the JWT `sub` and `iss` claims at authentication (401 if either is missing, empty or whitespace, including on reads; `nameid` is not accepted). Logout clears both cookies; there is no
  server-side revocation, so a copied token stays valid until its expiry. `GET /api/v1/session` returns the CSRF
  token when the request authenticates with the session cookie so the dashboard can recover it after a reload
  (the CSRF cookie is `Path=/api` and is not visible to a page at `/`). The API accepts the Bearer header or,
  when token-exchange login is enabled, the session cookie through the same JWT validation, policies and
  rate-limit partition (issuer + subject). When login is off, the session cookie is ignored (fail closed).
  Cookie-authenticated mutations require `X-CSRF-Token` and an allowed Origin or `Sec-Fetch-Site: same-origin`;
  Bearer-header requests are exempt. Token-exchange login is off unless `Authentication:Session:AllowSessionLogin`
  is set. The dashboard proxy clears `X-Forwarded-For`, `X-Real-IP` and `Forwarded`. Non-Secure cookies (`CookieSecure=false`) are allowed only in Development, or in the local compose
  `Demo` environment with `AllowInsecureCookies=true`; the API logs a warning and refuses to start if that
  combination is used in Production or Staging. The dashboard CSP is unchanged; the auth client never stores
  tokens in web storage. OIDC sign-in remains a follow-up.

### Changed (breaking)
- Role claims are read from exactly one configured type (`Authentication:RoleClaimType`, default `role`). Bearer,
  cookie authentication and session login all honor that single type; login copies roles only from it into the
  session JWT under the same type. Entra ID / Azure AD users should set the value to `roles`. Tokens that carry a
  role only in `roles` (under the default) or only in the URI claim type
  (`http://schemas.microsoft.com/ws/2008/06/identity/claims/role`) now get 403. Mapped `nameid` is no longer
  accepted as the subject (only JWT `sub`, with `iss`).

### Changed
- `Authentication:RoleClaimType` is trimmed before it is used and validated. After that trim, reserved JWT
  registered claim names (`sub`, `iss`, `aud`, `exp`, `nbf`, `iat`, `jti`) are refused at start-up,
  case-insensitively.
- `Authentication:RoleClaimType` must be a dedicated role claim. After trimming, start-up also refuses `name`,
  `nameid`, `unique_name`, `email`, `scope`, `scp`, and the corresponding ClaimTypes URIs (`Name`,
  `NameIdentifier`, `Email`, and `http://schemas.microsoft.com/identity/claims/scope`), case-insensitively.
- Dashboard (#17 follow-up): 502, 503 and 504 from the proxy, including a non-JSON HTML error page, use the same
  "could not be reached" message as a network failure, and the last alert list is kept. A unit test covers polling
  that pauses while the tab is hidden and resumes when it becomes visible.
- Session and Bearer authentication accept only the JWT `sub` and `iss` claims as the identity (inbound claim
  mapping is disabled; `nameid` and NameIdentifier are not a fallback). A token missing either claim, or with
  empty or whitespace values, is rejected with 401 at authentication on every endpoint, including reads.

- Document the `AlertAcknowledge` migration time (about 6 s per 500,000 existing rows in total; the two list indexes
  are created before the backfill, so they add about 1-1.8 s of that (building them after the backfill would take about 0.5 s); the `violations` lock is held for the
  whole migration), that the 500-character acknowledgement note limit is counted in UTF-16 code units, and that a
  local database which applied an earlier revision of that migration needs a re-migrate (migrating down and up again
  deletes existing acknowledgements). PostgreSQL tests now fail if the `alerts.violation_id` foreign key is missing
  or is not `ON DELETE RESTRICT`.

### Fixed
- Pin the transitive `Microsoft.Bcl.Cryptography` dependency to 10.0.16 (central transitive pinning) to resolve GHSA-jhxf-6qff-p2jg (CVE-2026-128145).
- Flaky gateway/simulator integration tests, mostly on the Windows runner (#44). The simulator stopped its
  FluentModbus server with a synchronous wait on a thread-pool thread (sync-over-async), which on a 2-vCPU runner
  starved the pool for seconds while the tests compared real time against 200 ms / 1.5 s / 2 s thresholds.
  `SimulatedDevice` now has `DisposeAsync`, `GoOfflineAsync` and `DropConnectionsAsync`, which stop the server on a
  dedicated thread. The Modbus reader's connect/read timeout runs on an injectable `TimeProvider` and is the only read
  timeout (no socket `ReceiveTimeout`). The backoff and offline/health tests run cadence, backoff and staleness on a
  stepped fake clock with real socket I/O, and logic-only simulator tests no longer depend on read timeouts.
- HangGuard's 60 s test deadline now trips on a dedicated thread, so it still fires when the thread pool is starved
  (#44). `SimulatedDevice.GoOnline` throws if a previous `GoOfflineAsync` has not completed.

### Added
- Alert model and acknowledge API (#16): an open alert is created in the same transaction as each rule violation
  (EF Core migration `AlertAcknowledge` with a backfill of existing violations). `GET /api/v1/alerts` (Viewer;
  `state`, `device`, `from`, `to`, `limit` 1-1000) and `POST /api/v1/alerts/{id}/acknowledge` (QualityEngineer or
  Admin; optional note, max 500 characters). Acknowledgement is idempotent and takes `acknowledgedBy` from the
  token's issuer and subject, never the body; 404/409 problem details; `xmin` optimistic concurrency. Severity is a
  static mapping of the Western Electric rule (rule 1 = High, rules 2-4 = Medium), a product choice that can become
  configurable later (#10). Notes reject control characters other than tab/CR/LF and bidirectional overrides (400);
  an `acknowledgedBy` longer than 512 characters is 400; `acknowledgedAt` is stored at microsecond precision; list
  indexes include `(raised_at DESC, id DESC)` and `(device, raised_at)`. Deploy the migration with the new gateway
  (an older writer can insert a violation without an alert); the backfill locks `violations` for about 4.4 s per
  500,000 rows; the `ON DELETE RESTRICT` foreign key is a consideration for retention (#42).
- CI job `Gateway integration (capped thread pool)`: `ShopFloorQc.Gateway.IntegrationTests` on Ubuntu with
  `DOTNET_ThreadPool_ForceMaxWorkerThreads=4`, `--blame-hang-timeout` 90 s, a 180 s step timeout, and a 10-minute job
  timeout. It detects a synchronous FluentModbus `Stop` under pool pressure probabilistically (2 of 10 runs at
  4 CPUs and 3 of 10 at 2 CPUs in test runs, about 20-30% per run) (#44).
- API rate limiting and request timeouts (#41): sliding window per client (token issuer + subject, else remote IP),
  429 problem details with `Retry-After`, applied before authorization; per-request timeout (default 10 s) that
  cancels the request token through the store to the EF Core / Npgsql query, 504 problem details; health endpoints
  exempt; `Api:RateLimitPermits`, `Api:RateLimitWindowSeconds`, `Api:RequestTimeoutSeconds` (validated at start-up).
  `Retry-After` is exact (time until enough permits leave the window, else the full window), from a
  `TimeProvider`-driven sliding-window limiter; forwarded headers are ignored for partitioning. Token validation
  pins the signing algorithm (`ValidAlgorithms`, default HS256 / RS256 with an authority) and requires `exp`.
- API authentication (#20, part 1): JWT bearer tokens (`Microsoft.AspNetCore.Authentication.JwtBearer` 10.0.15) with
  `Viewer` (all reads), `QualityEngineer` and `Admin` (reserved) policies and a fallback policy that protects every
  endpoint by default; `/health` and `/health/live` stay anonymous and status-only; 401/403 problem details; OpenAPI
  bearer security scheme; start-up refuses incomplete token settings outside Development; `dotnet user-jwts` for
  development tokens; compose maps required `API_JWT_*` variables and `tools/dev-token.sh` signs local test tokens.
- Docker / docker-compose demo stack (#29): multi-stage Dockerfiles with digest-pinned base images and non-root
  users for the API, gateway, simulator and dashboard (nginx-unprivileged); `compose.yaml` with PostgreSQL,
  health checks, internal networks for Modbus and the database, and only the API and dashboard published on
  127.0.0.1; `.env.example` (placeholders only); CI `compose` job (image build + smoke test); Dependabot for
  Docker and Compose. Simulator `--bind` option (default loopback); gateway `Gateway:HealthFilePath` health file
  for container health checks. See docs/DOCKER.md.
- PostgreSQL persistence (#11): `ShopFloorQc.Storage.Postgres` (EF Core 10.0.15 + Npgsql 10.0.4) with the
  `InitialSchema` migration, `Storage:Provider` / `ConnectionStrings:ShopFloorQc` configuration (env or user-secrets),
  optional `Storage:MigrateOnStartup`, and a gateway write path (bounded buffer, batching, retries, drop counters,
  `persistence` health check). The API reads the same database. `dotnet-ef` local tool manifest. CI job against a
  digest-pinned PostgreSQL 17 service container.
- Web API (#12, partial): `ShopFloorQc.Api` read-only minimal API (devices, characteristics, measurements,
  individuals-chart state with Western Electric rule hits, violations), `/health` (store readiness, status only)
  and `/health/live`, OpenAPI document in Development, RFC 9457 problem details for errors and validation,
  security response headers, loopback binding and host filtering by default. SignalR stream still open.
- API start-up guard: refuses non-loopback listen URLs or wildcard `AllowedHosts` unless `Api:AllowRemoteAccess=true`.
  Also covers `Kestrel:Endpoints:*:Url` (env, command line, appsettings), hostname endpoints and `HTTPS_PORTS`, plus a
  run-time check of the actually bound addresses that stops the host (exit code 3) and aborts requests until it passes.
  `[::1]` added to the default `AllowedHosts`.
  Security headers also on 500 and Host-rejection responses (which are problem details); Kestrel `Server` header off.
- `ShopFloorQc.Storage`: `IQcStore` contract and `InMemoryQcStore`.
- Gateway validates device and characteristic names against the route-safe pattern
  `^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z`.
- Dependabot: ignore semver-major for Microsoft.AspNetCore.*, Microsoft.EntityFrameworkCore* and
  Npgsql.EntityFrameworkCore.*; group Microsoft.AspNetCore.*.

### Added
- Stale-reading detection (#30): optional per-device `UpdateCounterAddress`; polls whose device update counter
  has not changed are skipped instead of feeding repeated values to SPC. Counter wrap, missed updates and device
  restarts are handled; new metrics `shopfloorqc.gateway.polls.stale_skipped` and
  `shopfloorqc.gateway.device.updates_missed`; warning when the counter is frozen. The simulator now publishes an
  update counter at HR0 and measurements at HR1..HRn (`SimulatedDevice.PublishUpdate`). See docs/STALE-READINGS.md.
- Validator: block must not run past address 65535.
- M1 Gateway:
  - Per-device register maps (#2): named characteristics with area, address, data type (int16, uint16, float32
    with configurable word order), scale and offset; adjacent registers merged into reads of at most 125
    registers; validation of duplicates, overlaps and address range. SPC state is now keyed by
    (device, characteristic). Legacy `StartAddress`/`RegisterCount`/`Scale` still works.
  - Input registers, FC04 (#3), including an update counter in the input table.
  - Reconnect/backoff (#4): `ExponentialBackoff` with configurable `MaxBackoffMs`; tests with `FakeTimeProvider`
    and against a simulator that goes offline or drops connections.
  - Health checks and metrics (#5): `devices` and `channel` health checks with a status-change logger;
    poll duration/error/invalid-value metrics and channel-depth / connected-devices gauges; per-device status
    (`DeviceStatusTracker`).
  - Simulator scenarios (#6): steady, drift, shift, noise-burst, disconnect (`ScenarioGenerator`, CLI `--scenario`).

### Changed
- Modbus client now decodes registers big-endian (the Modbus convention); the simulator stores registers
  big-endian. Previously both sides used little-endian, which only worked against the simulator.
- `IRegisterReader.ReadHoldingRegistersAsync()` replaced by `ReadRegistersAsync(area, start, count)` returning `ushort[]`.
- `Measurement` now carries `Characteristic` and `Area`.

### Added
- Initial skeleton:
  - `ShopFloorQc.Spc`: statistics, X-bar/R limits, Cp/Cpk, Western Electric rules 1-4.
  - `ShopFloorQc.Gateway`: multi-device Modbus TCP polling worker (FluentModbus), bounded channel, SPC monitor.
  - `tools/ModbusSimulator`: loopback Modbus TCP simulator for development and CI.
  - xUnit unit and integration tests; React + Vite + TypeScript dashboard with Vitest tests.
  - CI (build/test, dependency audit, gitleaks), Dependabot, contribution and security docs, MVP roadmap.
- Review fixes for PR #1:
  - SPC monitor now uses frozen individuals-chart limits from a baseline (`SpcBaselineSize`, replaces `SpcWindowSize`); the tested point no longer influences its own sigma, so Rule 1 fires with small baselines and sustained shifts are not masked. New `IndividualsChart` in the SPC library.
  - Retargeted to .NET 10 (LTS); Microsoft.Extensions.* 10.0.15; CI runs .NET on Linux and Windows.
  - Nested device options validated on start (`GatewayOptionsValidator`), unique device names required.
  - Async connect with timeout, all resolved addresses tried, descriptive error for unresolvable hosts, per-read timeout.
  - Readers disposed when reader creation fails; dropped measurements counted and logged.
  - Dashboard no longer crashes on zero-variation data; Node engines declared (22.12+ or 24).
  - LICENSE holder set to Amitay Manzur (MIT).
