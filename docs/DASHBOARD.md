# Dashboard

`dashboard/` is a React 19 + Vite + TypeScript single-page app, served by nginx in compose and by `npm run dev`
locally. In both, `/api/` is proxied to the API so the browser stays same-origin; the Content-Security-Policy
(`default-src 'self'`) is unchanged. See [API.md](API.md#session-cookie-dashboard) for the session cookie and CSRF
design (#20) that this page builds on.

## Signing in

1. Mint a short-lived token: `tools/dev-token.sh QualityEngineer 15` (compose, from `.env`) or
   `dotnet user-jwts create ...` (Development, see [API.md](API.md#authentication)).
2. Open the dashboard and paste the token into **Access token**. It is sent once to `POST /api/v1/session` and
   removed from the page immediately. The server answers with an HttpOnly session cookie and a CSRF token, which
   the page keeps in memory only. Nothing is written to `localStorage` or `sessionStorage`, and the page never
   reads the JWT back.
3. A reload keeps the session (the CSRF token is fetched again from `GET /api/v1/session`). The session ends after at most
   15 minutes or on **Sign out**; a 401 anywhere returns to the sign-in form. Logout does not revoke the token
   ([#64](https://github.com/902amitay/shopfloor-qc/issues/64)).

Token sign-in is off outside Development unless `Authentication:Session:AllowSessionLogin` is true (on in the compose
demo). A shared token for several operators is not recommended: `acknowledgedBy` and rate limits are keyed on the
token's issuer and subject.

## Control chart

After sign-in, the **Control chart** panel sits above the alerts list.

- **Selection**: device and characteristic lists come from `GET /api/v1/devices`. The first device and its first
  characteristic are selected initially.
- **Data**: `GET /api/v1/devices/{device}/characteristics/{characteristic}/chart` with the latest 100 points. The
  response is validated before it is drawn.
- **Drawing**: an SVG with an individuals panel (center line, UCL, LCL, dotted ±1σ and ±2σ lines) and a moving-range
  panel (UCL). Points that hit a Western Electric rule are marked in red; hovering a point shows its time, value and
  rules. A status badge shows in control, out of control or baseline pending.
- **Refresh**: every 15 seconds while the page is visible, or with the **Refresh** button.
- **States**: loading, no devices, no measurements yet, and errors are shown as text. A 401 returns to sign-in.

## Process capability

Below the alerts list, the **Process capability** panel reads `GET /api/v1/capability` and shows live Cp and Cpk per
characteristic with configured specification limits, with sample count, mean, sigma and status. If no specification
limits are configured, the panel says so. It refreshes every 30 seconds. Nothing is shown before sign-in.

## Alerts

- **List**: `GET /api/v1/alerts`, default `state=Open`, `limit=100`, newest first. Filters: state (Open,
  Acknowledged, All), device, from and to (entered and shown in UTC; `to` is exclusive) and limit (1-1000). The list
  refreshes every 30 seconds while the page is visible (polling until the live stream, #12). The API has no
  offset or cursor, so when the limit is reached the page says older alerts are hidden; narrow the date range or
  device, or raise the limit.
- **Acknowledge**: a button on each open alert, shown only when `GET /api/v1/session` reports `QualityEngineer` or
  `Admin`. The page never decodes the token; the API stays the authority and still answers 403 for any other role.
  The form takes an optional note, at most 500 UTF-16 code units, with tab, CR and LF allowed and other control
  characters and bidirectional overrides refused (the API's rules). The request carries the CSRF token in
  `X-CSRF-Token` and never an acknowledger: the API takes `acknowledgedBy` from the token. Acknowledging is
  idempotent, so if someone else got there first the page shows the original acknowledger, time and note.
- **Errors**: 401 returns to sign-in, 400 shows the API's messages (note errors beside the field), 403 explains
  that the role or CSRF check refused the request, 404 refreshes the list, 409 offers a retry, 429 shows the
  `Retry-After` seconds, and network errors (including a 502, 503 or 504 from the proxy, with or without a JSON body) keep the last list on screen and use the same “could not be reached” message. Results and errors are announced in
  `aria-live` / `role="alert"` regions, the form is keyboard operable (Escape closes it and focus returns to the button).
- **Rendering**: notes, device names and every other server value are rendered as React text nodes. The code never
  uses `dangerouslySetInnerHTML`, and tests check that markup in a note stays text.

## Tests

`cd dashboard && npm ci && npm run lint && npm test && npm run build`. Component and client tests run under jsdom
with Testing Library and a fake `fetch`; they cover role gating, the CSRF header, every error state, note validation,
safe rendering and the no-web-storage rule. The compose smoke test in CI exercises the real proxy, cookie and CSRF path.
