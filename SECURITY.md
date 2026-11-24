# Security Policy

## Reporting a vulnerability

Please do **not** open a public issue. Use GitHub's private vulnerability reporting for this repository (Security tab -> "Report a vulnerability"), or contact the repository owner privately. Expect an acknowledgement within 7 days.

## Supported versions

Pre-release (0.x). Only the latest `main` receives fixes.

## Threat model summary

| Area | Threat | Mitigation (current / planned) |
|---|---|---|
| Modbus TCP | No authentication or encryption: spoofed slaves, tampered readings, sniffing | Gateway is read-only (no write function codes); deploy on an isolated OT segment / VLAN with firewall allow-lists; planned: plausibility checks and range validation (M4/M5) |
| Gateway | Malformed/oversized responses, slow devices | FluentModbus frame parsing, bounded register counts (1..125), read/connect timeouts, per-device isolation and backoff, bounded channel |
| Gateway | Spoofed or faulty device update counter (frozen counter suppresses all readings; a counter that changes on every poll defeats stale detection) | Counter is optional and read in the same response as the values; skips are counted (`polls.stale_skipped`) and a frozen counter logs a warning after 10 polls; stale devices reported by the `devices` health check |
| Gateway | Malformed values (NaN/infinity float32, wrong word order) | Non-finite values are dropped and counted (`measurements.invalid`); word order is explicit per device; range plausibility checks planned (M5 #22) |
| Gateway | Health/metrics data leaking topology | Health and metrics stay in-process (logs, `Meter`); no endpoint yet. Health data contains device names and error messages (host:port), so the future `/health` endpoint (M3) must be authenticated or reduced to status only |
| Gateway | Misconfiguration exposing devices | Options validation on start; config via appsettings/env vars, no secrets in repo |
| Simulator | Accidental exposure on a network | Binds to 127.0.0.1 by default and warns on any other `--bind`; the compose stack binds it only on the internal `plant` network; dev/CI use only |
| Web API | Unauthorized read access to quality data | JWT bearer authentication (#20): every `/api/v1` endpoint needs a signed, unexpired token with the right issuer/audience and a read role (`Viewer`, `QualityEngineer` or `Admin`); a fallback policy protects any endpoint that does not opt out; only `/health` and `/health/live` (status text only) and the Development OpenAPI document are anonymous. 401/403 are problem details without validation details. Outside Development the API refuses to start without complete token validation settings (audience plus an https `Authority`, or issuer plus a signing key of at least 32 bytes). Keys come only from environment variables / user-secrets; tests generate keys at run time. Integration tests cover missing, expired, not-yet-valid, wrong-issuer/audience, bad-signature, unsigned and wrong-role tokens, with mutation runs. No OIDC sign-in or dashboard login yet. |
| Web API | Network exposure | Read-only (GET only), binds to 127.0.0.1 and filters Host headers (`localhost;127.0.0.1;[::1]`) by default. Unless `Api:AllowRemoteAccess=true`: start-up refuses non-loopback `Urls`, non-loopback `Kestrel:Endpoints:*:Url` from any configuration source (env, command line, appsettings; hostname endpoints count as all interfaces), `HTTP_PORTS`/`HTTPS_PORTS`, and missing or wildcard `AllowedHosts`; after start the actually bound addresses (`IServerAddressesFeature`) are checked and any non-loopback address stops the host (exit code 3), with requests aborted until the check passes (fail closed). Tests run the real executable for the env/command-line/hostname/HTTPS_PORTS forms and fail if appsettings.json widens the defaults. No TLS yet: bearer tokens travel in clear text, so keep remote access on a trusted network |
| Web API | Injection / path tricks via route and query input | Names restricted to `^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z` (regex with timeout; `\z` rejects a trailing newline), limits capped (5000 / 1000), time windows validated; no string-built queries |
| Web API | Information disclosure in errors / health | Problem details without exception text or stack traces; `/health` returns status text only; OpenAPI only in Development unless enabled |
| Web API | Resource exhaustion | Page size caps; per-client sliding-window rate limit (token issuer + subject, else remote IP; before authorization, so 401/403 floods count) with 429 problem details and `Retry-After`; per-request timeout that cancels the request token down to the EF Core / Npgsql query (cancelled in PostgreSQL, 504 problem details); health endpoints exempt (#41). No forwarded-headers handling yet: behind a proxy anonymous clients share one budget |
| Database | Credential leak | Connection string only from env (`ConnectionStrings__ShopFloorQc`) or user-secrets; committed appsettings contain none (tested); CI uses throwaway credentials for an ephemeral container; errors and health responses do not echo connection details (tested); EF sensitive-data logging off |
| Database | SQL injection | LINQ queries; the two upserts are parameterized `ExecuteSqlAsync` interpolations (hostile names tested); names validated before they reach the store |
| Database | Unbounded growth / outage | Gateway buffer is bounded and drops oldest with counters; failed batches retried then dropped; polling never blocks on the database. Retention not yet implemented |
| Dashboard / API | Unauthorized access, XSS, CSRF | Planned (M5): authentication, CORS allow-list, CSP headers; React escapes output by default |
| Containers | Container escape / privilege escalation | Multi-stage images with digest-pinned bases; non-root runtime users (checked in CI); read-only root file system, `cap_drop: [ALL]`, `no-new-privileges` (PostgreSQL: `no-new-privileges` only, its entrypoint drops to uid 70) |
| Containers | Network exposure of the demo stack | Modbus (`plant`) and PostgreSQL (`backend`) networks are `internal`; only the API and the dashboard are published, on 127.0.0.1 only (checked in CI); `Api__AllowRemoteAccess=true` is set only inside the compose file, with an explicit `AllowedHosts` list |
| Containers | Credentials in images or git | `.env` git-ignored and excluded from the build context; `.env.example` has placeholders only and an empty `POSTGRES_PASSWORD`; compose refuses to start while it is unset or empty (test + CI); CI generates a random password per run |
| Supply chain | Vulnerable or malicious dependencies | Central package pinning, lockfile, Dependabot, `dotnet list package --vulnerable` and `npm audit` in CI, pinned action SHAs |
| Secrets | Credentials committed to git | `.gitignore` for env/key files, gitleaks in CI |
