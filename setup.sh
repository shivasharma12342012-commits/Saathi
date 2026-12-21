#!/usr/bin/env sh
set -eu

ROOT="$(cd "$(dirname "$0")" && pwd)"
echo "==> Saathi Setup"

if [ ! -x "$ROOT/.venv/bin/python" ]; then
  if command -v uv >/dev/null 2>&1; then
    uv venv --python 3.12 "$ROOT/.venv"
    uv pip install --python "$ROOT/.venv/bin/python" -e "$ROOT[dev,voice]"
  elif command -v python3 >/dev/null 2>&1; then
    python3 -m venv "$ROOT/.venv"
    "$ROOT/.venv/bin/python" -m pip install -e "$ROOT[dev,voice]"
  else
    echo "error: Python 3.11+ or uv is required." >&2
    exit 1
  fi
fi

if [ -f "$ROOT/ui-web/package.json" ] && command -v npm >/dev/null 2>&1; then
  echo "==> Building Astryx Control Center..."
  (cd "$ROOT/ui-web" && ([ -d node_modules ] || npm install --no-audit --no-fund) && npm run build)
fi

"$ROOT/.venv/bin/saathi" setup || true
echo ""
echo "==> Ready. Run: .venv/bin/saathi check"
echo "    Start brain + UI: .venv/bin/saathi start --ui"
