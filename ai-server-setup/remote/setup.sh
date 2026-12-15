#!/usr/bin/env bash
# Installs and starts skier233's nsfw_ai_model_server on a rented vast.ai machine.
# Uploaded and run over SSH by Cove's "AI Server Setup" extension. Safe to run again:
# finished steps are skipped, and a running server is left alone.
set -euo pipefail
exec 2>&1

ROOT=/opt/cove-ai
SRV="$ROOT/server"
VENV="$ROOT/venv"
PY="$VENV/bin/python"
REPO=skier233/nsfw_ai_model_server
VERSION="${SERVER_VERSION:-latest}"
PORT="${SERVER_PORT:-8000}"
IDLE_MINUTES="${IDLE_MINUTES:-0}"
IDLE_ACTION="${IDLE_ACTION:-stop}"
STEP_PREFIX="##step "

step() { echo "${STEP_PREFIX}$*"; }

mkdir -p "$ROOT/uploads"
cd "$ROOT"
touch ~/.no_auto_tmux 2>/dev/null || true

step "Checking the machine"
if command -v nvidia-smi >/dev/null 2>&1; then
  nvidia-smi --query-gpu=name,memory.total,driver_version --format=csv,noheader || true
else
  echo "nvidia-smi not found: the server will run without a GPU, which is very slow."
fi
for tool in curl tar; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "Installing $tool"
    (apt-get update -qq && apt-get install -y -qq "$tool") >/dev/null
  fi
done

if ! command -v uv >/dev/null 2>&1 && [ ! -x "$ROOT/bin/uv" ]; then
  step "Installing uv (Python installer)"
  mkdir -p "$ROOT/bin"
  curl -fsSL https://github.com/astral-sh/uv/releases/latest/download/uv-x86_64-unknown-linux-gnu.tar.gz \
    | tar -xz --strip-components=1 -C "$ROOT/bin"
fi
UV="$(command -v uv || echo "$ROOT/bin/uv")"
export UV_CACHE_DIR="$ROOT/uv-cache" UV_PYTHON_INSTALL_DIR="$ROOT/python"

if [ ! -f "$SRV/.cove-installed" ]; then
  if [ "$VERSION" = "latest" ]; then
    VERSION="$(curl -fsSL "https://api.github.com/repos/$REPO/releases/latest" \
      | sed -n 's/.*"tag_name": *"\([^"]*\)".*/\1/p' | head -n1 || true)"
    [ -n "$VERSION" ] || VERSION=main
  fi
  step "Downloading the AI server ($VERSION)"
  rm -rf "$SRV.new" && mkdir -p "$SRV.new"
  if [ "$VERSION" = "main" ]; then
    url="https://github.com/$REPO/archive/refs/heads/main.tar.gz"
  else
    url="https://github.com/$REPO/archive/refs/tags/$VERSION.tar.gz"
  fi
  curl -fsSL "$url" | tar -xz --strip-components=1 -C "$SRV.new"
  # Keep models, licenses and settings from an earlier install.
  if [ -d "$SRV" ]; then
    cp -a "$SRV/models/." "$SRV.new/models/" 2>/dev/null || true
    cp -an "$SRV/config/." "$SRV.new/config/" 2>/dev/null || true
    rm -rf "$SRV"
  fi
  mv "$SRV.new" "$SRV"

  step "Installing Python 3.12 and the server's packages (a few GB, takes a few minutes)"
  "$UV" venv --quiet --allow-existing --python 3.12 "$VENV"
  "$UV" pip install --python "$PY" --index-strategy unsafe-best-match -r "$SRV/install/requirements.txt"
  wheel="$(ls "$SRV"/dist/ai_processing-*-cp312-cp312-linux_x86_64.whl | head -n1)"
  "$UV" pip install --python "$PY" "$wheel"

  step "Preparing the server's database"
  (cd "$SRV" && "$PY" migrate.py)
  echo "$VERSION" > "$SRV/.cove-installed"
else
  echo "AI server already installed ($(cat "$SRV/.cove-installed"))."
fi

step "Installing your model files"
"$PY" "$ROOT/install_models.py" "$ROOT/uploads" "$SRV"

step "Starting the AI server"
if pgrep -f "$ROOT/launch.py" >/dev/null 2>&1; then
  if [ -f "$ROOT/.restart" ]; then
    echo "Restarting so new model files are picked up."
    pkill -f "$ROOT/launch.py" || true
    sleep 3
  else
    echo "The server is already running."
  fi
fi
rm -f "$ROOT/.restart"
if ! pgrep -f "$ROOT/launch.py" >/dev/null 2>&1; then
  # setsid and </dev/null detach it from this SSH session, which would otherwise stay open.
  cd "$SRV"
  setsid nohup "$PY" "$ROOT/launch.py" "$SRV" </dev/null >>"$ROOT/server.log" 2>&1 &
  cd "$ROOT"
fi

if [ "$IDLE_MINUTES" != "0" ]; then
  if ! pgrep -f "$ROOT/watchdog.py" >/dev/null 2>&1; then
    setsid nohup "$PY" "$ROOT/watchdog.py" "$IDLE_MINUTES" "$IDLE_ACTION" </dev/null >>"$ROOT/watchdog.log" 2>&1 &
  fi
fi

step "Waiting for the server to answer"
for i in $(seq 1 180); do
  if curl -fsS -o /dev/null "http://127.0.0.1:$PORT/v4/models/catalog" 2>/dev/null; then
    echo "The AI server answers on port $PORT."
    exit 0
  fi
  if ! pgrep -f "$ROOT/launch.py" >/dev/null 2>&1; then
    echo "The AI server stopped. Last lines of its log:"
    tail -n 40 "$ROOT/server.log" || true
    exit 3
  fi
  sleep 2
done
echo "The AI server did not answer within 6 minutes. Last lines of its log:"
tail -n 40 "$ROOT/server.log" || true
exit 4
