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
| Simulator | Accidental exposure on a network | Binds to 127.0.0.1 only; dev/CI use only |
| Dashboard / API | Unauthorized access, XSS, CSRF | Planned (M5): authentication, CORS allow-list, CSP headers; React escapes output by default |
| Supply chain | Vulnerable or malicious dependencies | Central package pinning, lockfile, Dependabot, `dotnet list package --vulnerable` and `npm audit` in CI, pinned action SHAs |
| Secrets | Credentials committed to git | `.gitignore` for env/key files, gitleaks in CI |
