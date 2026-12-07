#!/usr/bin/env bash
# The quality gate. Must pass before every commit and in CI.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"
TMP="$(mktemp -d)"; trap 'rm -rf "$TMP"' EXIT
step() { printf '\n\033[1;35m== %s\033[0m\n' "$*"; }
step "scripts"
for f in scripts/*.sh scripts/hooks/*; do bash -n "$f"; done
node --check scripts/cf-assets.mjs && node --check worker/index.js
step "dotnet format"
dotnet format --verify-no-changes --no-restore
step "dotnet build (warnings are errors)"
dotnet build -c Release --no-restore -warnaserror
step "dotnet test (unit, analyzers, end-to-end proof)"
dotnet test -c Release --no-build
step "dotnet pack"
dotnet pack -c Release --no-build -o "$TMP/packages"
ls "$TMP/packages"/*.nupkg >/dev/null
step "site"
(cd site && npm run check)
step "deploy dry run"
bash scripts/deploy.sh --dry-run
printf '\n\033[1;32m✔ all checks passed\033[0m\n'
