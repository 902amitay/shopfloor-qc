# Web API

`src/ShopFloorQc.Api` is an ASP.NET Core (.NET 10) minimal API over the QC store (`IQcStore`). The gateway
writes measurements, frozen limits, violations (and their alerts) and device status into the store. With `Storage:Provider=Postgres`
the API reads the PostgreSQL database the gateway writes ([STORAGE.md](STORAGE.md)). The default is an in-process
`InMemoryQcStore`, which only has data in tests.

Base path `/api/v1`. Every `/api/v1` QC endpoint requires a JWT with a read role, as an `Authorization: Bearer`
header or, when token-exchange login is enabled, an HttpOnly session cookie (see [Authentication](#authentication)). JSON, camelCase, timestamps ISO 8601 (UTC). Errors are RFC 9457 problem details
(`application/problem+json`); validation errors carry an `errors` object keyed by parameter.

| Method | Path | Query | Returns |
|---|---|---|---|
| GET | `/api/v1/devices` | - | Devices with last status (`Connected`, `Failing`, `Unknown`, ...) and their characteristics |
| GET | `/api/v1/devices/{device}/characteristics` | - | Characteristics with measurement count and last timestamp; 404 for an unknown device |
| GET | `/api/v1/devices/{device}/characteristics/{characteristic}/measurements` | `from`, `to` (ISO 8601; `from` inclusive, `to` exclusive), `limit` (1-5000, default 500) | Most recent measurements in the window, oldest first |
| GET | `/api/v1/devices/{device}/characteristics/{characteristic}/chart` | same, `limit` default 200 | Individuals chart: limits (`frozen` from the gateway, else `provisional` from the oldest `Api:BaselineSize` points), points with moving range and Western Electric rule hits, status `in-control` / `out-of-control` / `baseline-pending` |
| GET | `/api/v1/capability` | - | Cp/Cpk, mean, sample sigma, sample count and status per characteristic that has specification limits configured in `Capability:Specifications`; empty list when none are configured |
| GET | `/api/v1/violations` | `device`, `characteristic` (requires `device`), `from`, `to`, `limit` (1-1000, default 100) | Stored rule violations, newest first |
| GET | `/api/v1/alerts` | `state` (`Open` or `Acknowledged`), `device`, `from`, `to`, `limit` (1-1000, default 100) | Alerts raised from rule violations, newest first. `severity` is High for Western Electric rule 1 and Medium for rules 2-4 (a product choice, configurable later with #10) |
| POST | `/api/v1/alerts/{id}/acknowledge` | JSON body `{ "note": "..." }` (`note` optional, max 500 characters counted as UTF-16 code units (the same measure as .NET `string.Length`); tab, CR and LF are allowed; other control characters and bidirectional overrides are rejected) | Acknowledge an alert (`QualityEngineer` or `Admin`). Idempotent: a second acknowledgement returns 200 with the original acknowledger, time and note. `acknowledgedBy` is the token's JWT `iss` and `sub` claims (`issuer|subject`), never a field on the body and never `nameid` or a mapped NameIdentifier; a missing `sub` or `iss` is already 401 at authentication (the endpoint still returns 400 if those claims cannot be read). 400 if that value is longer than 512 characters. `acknowledgedAt` is stored at microsecond precision. 400 if the note is too long or contains a disallowed character, 404 if the id is unknown, 409 on a concurrent update |
| POST | `/api/v1/session` | JSON body `{ "token": "<jwt>" }` | Exchange a JWT for a short-lived HttpOnly session cookie (at most 15 minutes) and a CSRF token bound to that session. Enabled in Development (`appsettings.Development.json`) and when `Authentication:Session:AllowSessionLogin` is true; otherwise 404. 401 if the token is invalid or if the JWT `sub` or `iss` claim is missing, empty or whitespace (only those two claims are the identity; `nameid` / NameIdentifier is not accepted, and there is no anonymous identity). 403 if the Origin is not allowed. The response body never includes the JWT. Anonymous; rate limited. |
| POST | `/api/v1/session/logout` | - | Clears the session and CSRF cookies. Does not revoke the session token or the original JWT; both stay valid until their expiry. When a session cookie is present, the CSRF header and Origin check are required. Anonymous. |
| GET | `/api/v1/session` | - | `{ "authenticated", "role", "expiresAt", "csrfToken" }` from the cookie or bearer credential. `csrfToken` is set only when the request authenticates with the session cookie (not when a Bearer header is present), so the dashboard can recover it after a reload. Never returns the JWT. Anonymous. |
| GET | `/health` | - | Readiness (store ping): `Healthy` 200 / `Unhealthy` 503, status text only; anonymous |
| GET | `/health/live` | - | Liveness: 200 while the process runs; anonymous |
| GET | `/openapi/v1.json` | - | OpenAPI 3 document with a `Bearer` (JWT) security scheme; only in Development (anonymous) or with `Api:ExposeOpenApi=true` (token required) |

Names in routes and filters must match `^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z` (`\z`, so a trailing newline is rejected). The gateway enforces the same rule
on device and characteristic names at start-up.

Provisional limits are computed from the same points they are tested against. They are a hint while the
gateway has not frozen a baseline yet, not a Phase II test.

## Authentication

JWT credentials (#20), validated by ASP.NET Core's `JwtBearer` handler (`Microsoft.AspNetCore.Authentication.JwtBearer`
10.0.15, MIT). The same validation, role policies and rate-limit partition (issuer + subject) apply whether the JWT
arrives as an `Authorization: Bearer` header or in the HttpOnly `sfqc.session` cookie. Cookie authentication is used
only when token-exchange login is enabled; otherwise the cookie is ignored (fail closed). Session and Bearer both require the JWT `sub` and `iss` claims (missing, empty or whitespace values are rejected at authentication with 401 on every endpoint, including reads). Inbound claim mapping is disabled; `nameid` and NameIdentifier are not an identity, and there is no anonymous fallback. OIDC sign-in remains a follow-up
to #20; this slice adds a same-origin dashboard session, not an identity provider.

### Session cookie (dashboard)

The dashboard (compose nginx, and the Vite dev server) reverse-proxies `/api/` to the API so the browser stays
same-origin. The dashboard Content-Security-Policy is unchanged. JavaScript never reads the raw JWT and must not
put tokens in `localStorage` or `sessionStorage`.

- `POST /api/v1/session` with `{ "token": "<jwt>" }` validates the JWT and issues a **new** session JWT (same
  identity, expiry `min(original exp, now + LifetimeMinutes)`). It sets `sfqc.session` (HttpOnly, host-only,
  `Path=/api`, `SameSite=Strict`, lifetime matched to that expiry) and `sfqc.csrf` (not HttpOnly, same scope and
  lifetime, HMAC-bound to the session JWT with an HKDF-derived key). The body returns `csrfToken` and expiry and never includes either JWT.
  `LifetimeMinutes` defaults to 15 and the API refuses to start if it is set outside 1–15. Token-exchange login is
  **off by default**. It is on in Development and in the compose demo (`AllowSessionLogin=true`). In Production it
  stays disabled unless that flag is set explicitly. Cookie authentication is tied to that flag: when login is off,
  `sfqc.session` is ignored and a valid-looking cookie does not authenticate (protected endpoints return 401). Bearer
  headers are unchanged.
- Cookie Secure flag: when `CookieSecure` is unset, cookies are Secure outside Development and not Secure in
  Development (local HTTP). `CookieSecure=false` in any non-Development environment is a startup failure, except
  the local compose demo, which runs as `ASPNETCORE_ENVIRONMENT=Demo` (not Development and not Production) with
  `CookieSecure=false` and `AllowInsecureCookies=true` set explicitly. The API logs a warning whenever cookies are
  not Secure. Production and Staging refuse this combination even if the compose flags are copied. A production
  deployment should use OIDC instead of this exchange and should keep `Secure` cookies on TLS.
- Cookie-authenticated state-changing requests (anything other than GET/HEAD/OPTIONS/TRACE) must send
  `X-CSRF-Token` matching `sfqc.csrf` (fixed-time compare), that value must be the HMAC-SHA256 of `SFQC-CSRF-v1|` plus the session JWT using an HKDF-SHA256-derived key (info `SFQC-CSRF-v1`), and
  the request must be same-origin (`Sec-Fetch-Site: same-origin`) or carry an `Origin` listed in
  `Authentication:Session:AllowedOrigins`. A matching CSRF pair that is not bound to this session is rejected.
  A missing or `cross-site` Origin fails closed. Bearer-header requests are exempt from CSRF: the browser does not
  attach `Authorization` automatically, so a cross-site form cannot forge that credential. A dummy Bearer header
  is not allowed to fall back to the cookie on the same request.
- Any JWT presented in `sfqc.session` (not only tokens issued by login) is rejected with 401 if it has no `exp` or
  no `iat`, if `exp - iat` is longer than `LifetimeMinutes`, or if `exp` is later than now plus `LifetimeMinutes`
  plus the same 30-second clock skew used for JWT lifetime validation (`ApiAuthentication.TokenClockSkew`). Those
  extra cap checks are not applied to the Bearer header path. A token without a non-empty JWT `sub` or `iss` is rejected at authentication on both the cookie and Bearer paths (401 on every endpoint, including reads). Only those two claims are the identity: inbound claim mapping is off, and `nameid` / NameIdentifier is not accepted.
- `GET /api/v1/session` returns the bound CSRF token only when the request authenticates with the session cookie (not
  when a Bearer header is also present). The dashboard uses this after a page reload: the CSRF cookie is `Path=/api`,
  so a page at `/` cannot read it from `document.cookie`.
- `POST /api/v1/session/logout` clears both cookies. It does **not** revoke tokens: the session JWT and the
  original access token stay valid until their expiry (keep session lifetimes short; revocation is tracked in
  [#64](https://github.com/902amitay/shopfloor-qc/issues/64)). Login overwrites any previous session (no session id is accepted from the client, which avoids a typical
  session-fixation bind).
- The API does not trust `X-Forwarded-For`, `X-Real-IP` or `Forwarded`. The dashboard proxy (nginx and the Vite dev server) clears those headers so a client-supplied value is not passed through.
  The proxy sends `Host: api`, which is already in `AllowedHosts`. Rate limits for anonymous traffic behind the
  proxy still see the proxy address; authenticated traffic is partitioned by issuer + subject.

`tools/dev-token.sh` remains a CLI helper for minting a JWT to post once at login or to use as a Bearer header
from non-browser clients. A Development-only in-memory Bearer fallback exists in the dashboard auth client and is
disabled outside Vite dev (tested).

| Policy | Roles accepted (the configured role claim, default `role`) | Used by |
|---|---|---|
| `Viewer` | `Viewer`, `QualityEngineer`, `Admin` | every `/api/v1` read endpoint, including `GET /alerts` |
| `QualityEngineer` | `QualityEngineer`, `Admin` | `POST /api/v1/alerts/{id}/acknowledge` |
| `Admin` | `Admin` | reserved for administration (no Admin-only endpoint yet); also accepted by the QualityEngineer policy |

Exactly one JWT claim type carries the role, on Bearer, the session cookie and token-exchange login. The default is
`role` (`Authentication:RoleClaimType`). Set that key to `roles` for Entra ID / Azure AD access tokens. The configured
value is trimmed before it is used and validated. The type must be a dedicated role claim. A reserved identity,
protocol or registered JWT claim name (`sub`, `iss`, `aud`, `exp`, `nbf`, `iat`, `jti`, `name`, `nameid`,
`unique_name`, `email`, `scope`, `scp`, and the ClaimTypes URIs for name, name identifier, email, and
`http://schemas.microsoft.com/identity/claims/scope`) is refused at start-up, compared case-insensitively after
that trim. Those URIs are also refused by the simple-name rule. The session
JWT copies roles only from that same claim type and stores them under it, so a cookie cannot gain a role the Bearer
path would refuse. Tokens that carry a role only in `roles` (when the default is in use) or only in the long URI
claim (`http://schemas.microsoft.com/ws/2008/06/identity/claims/role`) are 403. A token that also carries a role in
the URI claim (or any type other than the configured one) is still authorized only from the configured type.
`GET /api/v1/session` reports the
role from the configured type only. Inbound claim mapping is disabled; mapped `nameid` is not accepted as `sub`.

- A fallback policy requires an authenticated user on every endpoint that does not opt out, so a new endpoint is
  protected by default. Only `/health` and `/health/live` (and `/openapi/v1.json` in Development) are anonymous.
  `/api/v1/session` login, logout and status are anonymous (login is still fail-closed when disabled; QC data
  endpoints are not).
- `/health` stays anonymous because container health checks and load balancers have no token. It returns the status
  text only (`Healthy` / `Unhealthy`), no check names, device names or exception text.
- 401 (no, expired, not-yet-valid, wrong issuer/audience, bad signature or unsigned token) and 403 (valid token without a
  read role; role names are case-sensitive) are problem details. `WWW-Authenticate` is a bare `Bearer` with no
  validation details. Clock skew is 30 s; tokens must be signed and carry `exp`. Only the configured signing algorithm is
  accepted (`ValidAlgorithms`; default `HS256` with `SigningKeys`, `RS256` with an `Authority`), so a token signed with
  the right key but another algorithm is rejected.
- Configuration lives under `Authentication:Schemes:Bearer`, from environment variables or user-secrets only; nothing
  secret is committed. Outside Development the API **refuses to start** unless it has `ValidAudience(s)` and either
  `Authority` (absolute https URL of the identity provider; keys come from its metadata) or `ValidIssuer(s)` plus
  `SigningKeys` (each with an `Issuer` that matches and a base64 value of at least 32 bytes). In Development an
  unconfigured API starts, but protected endpoints return 401.

| Key (environment variable form) | Meaning |
|---|---|
| `Authentication__Schemes__Bearer__Authority` | Identity provider (https). Production option; use instead of shared keys |
| `Authentication__Schemes__Bearer__ValidIssuer` (or `ValidIssuers__0`, ...) | Accepted `iss` |
| `Authentication__Schemes__Bearer__ValidAudiences__0` (or `ValidAudience`) | Accepted `aud` |
| `Authentication__Schemes__Bearer__SigningKeys__0__Issuer` / `__Value` | Symmetric key (base64, >= 32 bytes) for that issuer. Local/demo use |
| `Authentication__Schemes__Bearer__ValidAlgorithms__0` | Accepted signing algorithm (optional). Default `HS256` with signing keys, `RS256` with an authority. Unsupported values (e.g. `none`) refuse start-up |
| `Authentication__RoleClaimType` | JWT claim type that carries the role. Default `role`. Exactly one type is honored (Bearer, cookie and login). It must be a dedicated role claim. Use `roles` for Entra ID. The value is trimmed, then must be a non-empty simple name (a letter, then letters, digits, `_` or `-`; not a URI) and must not be a reserved identity, protocol or registered JWT claim (`sub`, `iss`, `aud`, `exp`, `nbf`, `iat`, `jti`, `name`, `nameid`, `unique_name`, `email`, `scope`, `scp`, or the ClaimTypes URIs for name, name identifier, email, and `http://schemas.microsoft.com/identity/claims/scope`; case-insensitive); invalid values refuse start-up |

Development tokens come from `dotnet user-jwts`, which stores the signing key in user-secrets (`UserSecretsId`
`shopfloorqc-api`). `appsettings.Development.json` holds only its issuer (`dotnet-user-jwts`) and audience
(`shopfloorqc-api`), which are not secrets:

```bash
dotnet user-jwts create --project src/ShopFloorQc.Api --role Viewer --audience shopfloorqc-api --output token
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ShopFloorQc.Api
curl -H "Authorization: Bearer <token>" http://127.0.0.1:5080/api/v1/devices
```

For the compose stack, `tools/dev-token.sh [role] [minutes]` signs a short-lived token with `API_JWT_SIGNING_KEY` from
`.env` ([DOCKER.md](DOCKER.md)). Tests sign tokens with a key generated at run time. The loopback guard
(`Api:AllowRemoteAccess`) is independent of authentication and unchanged.

## Rate limiting and request timeouts

#41, built on the ASP.NET Core rate limiting and request timeout middleware (shared framework, no extra packages).

- **Rate limit:** a sliding window per client, applied to `/api/v1` and the OpenAPI document.
  - An authenticated request is counted against its token's issuer + `sub`, so one user cannot use up another user's budget. A new token for the same subject shares the budget.
  - Anything else (no token or an invalid one) is counted against the remote IP address.
  - The limiter runs after authentication and before authorization, so floods of 401 and 403 requests (token guessing, wrong role) are throttled too.
  - A rejection is `429` problem details with `Retry-After` in whole seconds (rounded up), with no queueing. The value is exact: the time until enough of the client's permits leave the window, which can be up to the full window (60 s by default). If a limiter reports no retry time, the full window is sent.
  - The window is split into 6 segments; a permit taken in one segment returns when that segment leaves the window.
  - The log records only the partition kind (`user`/`ip`), not the subject or the address.
- **Request timeout:** each `/api/v1` request has a deadline (`Api:RequestTimeoutSeconds`). On expiry, `HttpContext.RequestAborted` is cancelled.
  - The endpoints pass that token to the store, and the store passes it to every EF Core query. Npgsql then sends a cancel request, and PostgreSQL stops the statement (`57014 canceling statement due to user request`).
  - The client gets `504` problem details.
  - A test proves the cancellation inside PostgreSQL by blocking a query on a table lock.
- `/health` and `/health/live` are neither rate limited nor subject to the timeout, so health checks are never throttled.
- `X-Forwarded-For`, `X-Real-IP` and `Forwarded` are ignored for partitioning: they are client-controlled, and rotating them does not escape the limit (tested). Behind a reverse proxy, the remote address is therefore the proxy's address, so anonymous clients behind one proxy share a budget. Authenticated users are unaffected.
- The request timeout middleware does nothing while a debugger is attached (framework behaviour).

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `Urls` | `http://127.0.0.1:5080` | Listen address. Loopback by default (no TLS yet) |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | Host header filter |
| `Api:BaselineSize` | 25 | Points used for provisional limits (match the gateway's `SpcBaselineSize`) |
| `Api:AllowRemoteAccess` | false | Unless this is true: (1) start-up fails when `Urls`, any `Kestrel:Endpoints:*:Url` (appsettings, env such as `Kestrel__Endpoints__Http__Url`, or command line such as `--Kestrel:Endpoints:Http:Url`) is not loopback (a hostname other than `localhost` counts as all interfaces), when `HTTP_PORTS`/`HTTPS_PORTS` is set, or when `AllowedHosts` is missing or not loopback-only (e.g. `*`, `0.0.0.0`, `+`); (2) after the server starts, the addresses it actually bound are checked and any non-loopback address stops the host with exit code 3; requests are aborted until that check has passed. Set it only on a trusted network: tokens travel in clear text without TLS |
| `Api:RateLimitPermits` | 120 | Requests per client in the window (#41). A client is the token's issuer + subject when authenticated, else the remote IP address |
| `Api:RateLimitWindowSeconds` | 60 | Sliding window (6 segments) |
| `Api:RequestTimeoutSeconds` | 10 | Deadline per `/api/v1` request; on expiry the request token is cancelled, which cancels the EF Core / Npgsql query in PostgreSQL, and the client gets 504 |
| `Api:ExposeOpenApi` | false (true in `appsettings.Development.json`) | Serve `/openapi/v1.json` |
| `Authentication:Session:AllowSessionLogin` | false (true in Development appsettings) | Allow `POST /api/v1/session` to exchange a JWT for a session cookie. Off unless set explicitly (compose demo sets it). |
| `Authentication:Session:LifetimeMinutes` | 15 (maximum 15) | Lifetime of a newly issued session token. Values outside 1–15 refuse to start. |
| `Authentication:Session:CookieSecure` | unset (Secure outside Development) | Override the cookie Secure flag. `false` is allowed in Development, or in the compose `Demo` environment with `AllowInsecureCookies=true`. Production and Staging refuse `false`. |
| `Authentication:Session:AllowInsecureCookies` | false | Opt-in for non-Secure cookies in the `Demo` environment only (local compose HTTP). Ignored in Development; rejected with `CookieSecure=false` in Production or Staging. |
| `Authentication:Session:CookieSameSite` | Strict | SameSite attribute for session and CSRF cookies |
| `Authentication:Session:AllowedOrigins` | empty (loopback Vite origins in Development) | Origins allowed to create a session and to send cookie-authenticated mutations |

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ShopFloorQc.Api
curl http://127.0.0.1:5080/health
curl http://127.0.0.1:5080/openapi/v1.json        # anonymous in Development
curl -H "Authorization: Bearer $(dotnet user-jwts create --project src/ShopFloorQc.Api --role Viewer --audience shopfloorqc-api --output token)" \
  http://127.0.0.1:5080/api/v1/devices
```

Responses carry `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer` and
`Cache-Control: no-store` (also on 500 and on rejected Host headers); Kestrel's `Server` header is off. A request with a
Host header outside `AllowedHosts` gets 400 problem details.

Not yet included: SignalR live stream (rest of #12), OIDC sign-in (#20 follow-up), CORS allow-list, API CSP/HSTS (#21),
forwarded-header handling for a trusted reverse proxy. The dashboard already sends a CSP; this change does not alter it.


## Capability configuration

Specification limits are engineering requirements, so they are configured, not stored as measurements. Section `Capability`:

| Key | Default | Meaning |
|---|---|---|
| `Capability:SampleSize` | 500 | Most recent measurements per characteristic used for the sample mean and sample standard deviation (2-5000) |
| `Capability:Specifications` | empty | List of `{ Device, Characteristic, Lsl, Usl }`. Names follow the device/characteristic name rule; USL must be greater than LSL; each pair may appear once. Invalid entries fail start-up |

Cp = (USL - LSL) / (6 sigma) and Cpk = min(USL - mean, mean - LSL) / (3 sigma), computed by `ShopFloorQc.Spc.Capability`.
Status: `capable` (Cpk >= 1.33), `marginal` (1.00 <= Cpk < 1.33), `incapable` (Cpk < 1.00), `insufficient-data` (fewer than two measurements or zero variation).
The compose stack configures demo limits 24.80-25.20 for `sim-01` HR1-HR4.
