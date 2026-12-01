# Docker / docker-compose demo stack (#29)

`compose.yaml` runs the whole pipeline on one machine:

```
simulator --(Modbus TCP, network "plant", internal)--> gateway --(network "backend", internal)--> postgres
                                                                                                  ^
dashboard (static + /api/ proxy, network "frontend")      api (networks "backend" + "frontend") --+
```

| Service | Image (built locally) | Base image (digest pinned) | User | Published on host |
|---|---|---|---|---|
| postgres | upstream | `postgres:17.12-alpine3.24@sha256:f9cf3e1f…d07d73` | entrypoint drops to `postgres` (uid 70) | nothing |
| simulator | `shopfloor-qc/simulator:local` | build `mcr.microsoft.com/dotnet/sdk:10.0.404-alpine3.24@sha256:0294f285…ba7`, run `mcr.microsoft.com/dotnet/runtime:10.0.15-alpine3.24@sha256:7518aaad…188` | 1654 (`app`) | nothing |
| gateway | `shopfloor-qc/gateway:local` | same SDK, run `dotnet/runtime:10.0.15-alpine3.24` | 1654 (`app`) | nothing |
| api | `shopfloor-qc/api:local` | same SDK, run `mcr.microsoft.com/dotnet/aspnet:10.0.15-alpine3.24@sha256:21c3f979…930` | 1654 (`app`) | `127.0.0.1:${API_PORT:-5080}` |
| dashboard | `shopfloor-qc/dashboard:local` | build `node:24.22.3-alpine3.24@sha256:116b800c…5f5`, run `nginxinc/nginx-unprivileged:1.30.6-alpine3.24@sha256:f5116ed4…df03` | 101 (`nginx`) | `127.0.0.1:${DASHBOARD_PORT:-5173}` |

Full digests are in the Dockerfiles and `compose.yaml`. Dependabot (`docker` and `docker-compose` ecosystems)
proposes digest/patch updates; majors of .NET, PostgreSQL and Node move with a deliberate retarget.
nginx stays on the stable (even-minor) line: mainline minors 1.31, 1.33, ... 1.39 of `nginxinc/nginx-unprivileged` are
ignored in `.github/dependabot.yml` as `~> 1.31.0`-style ranges (Dependabot cannot express "odd minor"); extend the list
when a new mainline minor appears.

## Quickstart

```bash
cp .env.example .env
# POSTGRES_PASSWORD is empty in .env.example and compose refuses to start until you set it, e.g.:
sed -i "s/^POSTGRES_PASSWORD=.*/POSTGRES_PASSWORD=$(openssl rand -hex 24)/" .env
# API_JWT_SIGNING_KEY is empty too; set it to base64 of at least 32 random bytes:
sed -i "s|^API_JWT_SIGNING_KEY=.*|API_JWT_SIGNING_KEY=$(openssl rand -base64 32)|" .env
docker compose up -d --build --wait
curl http://127.0.0.1:5080/health                # Healthy
# The API needs a token (#20); tools/dev-token.sh signs one with API_JWT_SIGNING_KEY from .env:
curl -H "Authorization: Bearer $(tools/dev-token.sh Viewer 15)" http://127.0.0.1:5080/api/v1/devices   # sim-01 appears after a few seconds
# Same-origin session via the dashboard proxy (cookie + CSRF); see docs/API.md.
open http://127.0.0.1:5173/                      # dashboard: sign in with `tools/dev-token.sh QualityEngineer 15`, then list and acknowledge alerts (docs/DASHBOARD.md)
docker compose down        # keep the database volume
docker compose down -v     # also delete the database volume
```

`.env` is git-ignored; `.env.example` contains placeholders only, and its `POSTGRES_PASSWORD` is empty. The password is
read only from the environment / `.env` (`${POSTGRES_PASSWORD:?...}` everywhere in `compose.yaml`), so compose refuses to
start when `POSTGRES_USER`, `POSTGRES_PASSWORD` or `POSTGRES_DB` is unset or empty (tested, and checked in CI).

The API runs as `Production` in compose, so it needs its token validation settings (#20). `compose.yaml` maps
`API_JWT_ISSUER`, `API_JWT_AUDIENCE` and `API_JWT_SIGNING_KEY` (all required, `${VAR:?...}`) to
`Authentication__Schemes__Bearer__*`; `.env.example` ships the issuer and audience names and an empty signing key, so
compose refuses to start until the key is set (tested, and checked in CI), and the API itself refuses to start with
an incomplete configuration. `tools/dev-token.sh [role] [minutes]` (default `Viewer`, 60) signs a short-lived HS256
token with that key for local testing; it passes the key to `openssl` on its command line, so use it only on a
single-user machine. A real deployment should use an identity provider (`Authentication__Schemes__Bearer__Authority`)
instead of a shared key. The CI smoke test checks 401 without a token, 403 without a read role and 200 for `Viewer`, then logs in through
the dashboard `/api/` proxy, lists alerts and posts an acknowledgement with the CSRF token. The compose file
sets `ASPNETCORE_ENVIRONMENT=Demo`, `Authentication__Session__AllowSessionLogin=true`, `CookieSecure=false` and
`AllowInsecureCookies=true` (HTTP demo, no TLS). Demo is not Development, so JWT configuration is still required
and OpenAPI stays closed. `CookieSecure=false` is refused at startup in Production and Staging, even with the
opt-in flag; the API logs a warning when cookies are not Secure. Session tokens last at most 15 minutes. The API and gateway connect as the database owner in this dev
stack; a least-privilege role is tracked in #43.

## Hardening

- Multi-stage builds: SDK / Node only in the build stage; the final images contain the published output only,
  owned by root and not writable by the runtime user.
- Non-root runtime users (1654 for .NET images, 101 for nginx). CI fails if an image's `Config.User` is empty,
  `root` or `0`.
- Containers (except PostgreSQL, whose entrypoint needs to `chown` its data directory) run with a read-only root
  file system, `cap_drop: [ALL]`, `no-new-privileges` and a small `tmpfs` on `/tmp`.
- Networks: `plant` (simulator <-> gateway, Modbus TCP) and `backend` (PostgreSQL) are `internal: true`, so they have
  no route outside the host and nothing on them is published. Only the API and the dashboard are published, and
  only on `127.0.0.1`.
- The API's start-up guard refuses non-loopback listen URLs unless `Api:AllowRemoteAccess=true`. Only the compose
  file sets it (`Api__AllowRemoteAccess=true`), because inside a container the API has to listen on all
  interfaces (`Urls=http://+:8080`) for the published port to reach it. `AllowedHosts` stays an explicit list
  (`localhost;127.0.0.1;[::1];api`), so other Host headers get 400. The dashboard proxies `/api/` to the API with
  `Host: api` and clears `X-Forwarded-For`, `X-Real-IP` and `Forwarded`. The API requires a JWT (#20, Bearer or session cookie) and rate
  limits per client (#41), but has no TLS: do not change the published address to `0.0.0.0` or put the stack on a
  shared network.
- Rate limiting in compose: requests to the published port are forwarded by Docker (docker-proxy or NAT), so the API
  sees the `frontend` network's gateway address as the client address, not the real client. Anonymous requests are
  partitioned by that address, so every anonymous client on the host shares one budget (120 requests per 60 s by
  default). This affects only unauthenticated requests, which get 401 anyway; authenticated requests are partitioned
  by token issuer + subject, so each user keeps their own budget. CI records the address the API sees (*Client address
  seen by the API* step). Forwarded headers are not trusted, and adding them needs an explicit trusted-proxy list.
- The simulator binds 127.0.0.1 by default; the compose file passes `--bind 0.0.0.0` because its container is only
  on the internal `plant` network. A non-loopback bind prints a warning.
- `.dockerignore` keeps `.git`, `.env*`, build outputs, tests and `node_modules` out of the build context.

## Health checks

| Service | Check |
|---|---|
| postgres | `pg_isready` |
| simulator | a socket is listening on port 5020 (`/proc/net/tcp*`; the image has no Modbus client) |
| api | `wget http://127.0.0.1:8080/health` (store readiness) |
| gateway | the gateway writes its overall health status to `Gateway:HealthFilePath` (`/tmp/health/gateway`) on every health evaluation; healthy when the file is younger than one minute and not `Unhealthy` |
| dashboard | `wget http://127.0.0.1:8080/healthz` (nginx) |

## Licences of the base images

| Image | Licence of the main component |
|---|---|
| postgres | PostgreSQL License |
| mcr.microsoft.com/dotnet/{sdk,runtime,aspnet} | MIT (.NET); Alpine packages under their own licences |
| node | MIT (Node.js); Alpine packages under their own licences |
| nginxinc/nginx-unprivileged | BSD-2-Clause (nginx) |

## Known limitations

- The API requires bearer tokens (#20) and applies per-client rate limits and request timeouts (#41, done), but it has no TLS: keep it on 127.0.0.1. Behind Docker's port forwarding or a reverse proxy, anonymous clients share one rate-limit budget (see above).
- The database grows without bound; retention and partitioning are #42.
- The API and gateway connect as the database owner; a least-privilege role is #43.
- No image vulnerability scanning or container resource limits yet.

## CI

The `compose` job in `.github/workflows/ci.yml` builds all images, checks that the runtime users are not root,
starts the stack with `docker compose up --wait`, checks `/health`, `/health/live`, the dashboard `/healthz`, that a
foreign Host header gets 400, that published ports are bound to 127.0.0.1 only, and that `sim-01` data reaches the
API through PostgreSQL. It always prints `docker compose ps` / logs and removes the stack with `down -v`.
