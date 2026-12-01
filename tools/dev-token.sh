#!/usr/bin/env bash
# Mint a short-lived HS256 JWT for the local compose stack (#20), signed with API_JWT_SIGNING_KEY from .env.
# Local testing only: production tokens come from your identity provider (Authority), not from a shared key.
# Usage: tools/dev-token.sh [role] [minutes]   (role: Viewer | QualityEngineer | Admin, default Viewer; default 60 min)
# Env:   ENV_FILE (default .env); API_JWT_ISSUER / API_JWT_AUDIENCE / API_JWT_SIGNING_KEY override the file.
set -euo pipefail
role="${1:-Viewer}"
minutes="${2:-60}"
env_file="${ENV_FILE:-.env}"

read_var() { # value from the environment, else from the env file
  local name="$1" value="${!1:-}"
  if [[ -z "$value" && -f "$env_file" ]]; then
    value="$(grep -E "^${name}=" "$env_file" | tail -n1 | cut -d= -f2- || true)"
  fi
  printf '%s' "$value"
}

issuer="$(read_var API_JWT_ISSUER)"
audience="$(read_var API_JWT_AUDIENCE)"
key="$(read_var API_JWT_SIGNING_KEY)"
if [[ -z "$issuer" || -z "$audience" || -z "$key" ]]; then
  echo "dev-token.sh: API_JWT_ISSUER, API_JWT_AUDIENCE and API_JWT_SIGNING_KEY must be set (in $env_file or the environment)" >&2
  exit 2
fi
if [[ ! "$role" =~ ^[A-Za-z]+$ || ! "$minutes" =~ ^[0-9]+$ ]]; then
  echo "dev-token.sh: role must be letters only and minutes a number" >&2
  exit 2
fi

b64url() { openssl base64 -A | tr '+/' '-_' | tr -d '='; }
key_hex="$(printf '%s' "$key" | openssl base64 -d -A | od -An -v -tx1 | tr -d ' \n')"
if (( ${#key_hex} < 64 )); then
  echo "dev-token.sh: API_JWT_SIGNING_KEY must be base64 of at least 32 bytes" >&2
  exit 2
fi

now="$(date +%s)"
header='{"alg":"HS256","typ":"JWT"}'
payload="$(printf '{"iss":"%s","aud":"%s","sub":"dev-%s","role":"%s","nbf":%d,"iat":%d,"exp":%d}' \
  "$issuer" "$audience" "$role" "$role" "$((now - 60))" "$now" "$((now + minutes * 60))")"
unsigned="$(printf '%s' "$header" | b64url).$(printf '%s' "$payload" | b64url)"
signature="$(printf '%s' "$unsigned" | openssl dgst -sha256 -mac HMAC -macopt "hexkey:$key_hex" -binary | b64url)"
printf '%s.%s\n' "$unsigned" "$signature"
