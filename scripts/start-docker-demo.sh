#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT_DIR"

MODE="${1:-normal}"
LOG_DIR="$ROOT_DIR/logs/demo"
mkdir -p "$LOG_DIR" secrets

require_cmd() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "Missing command: $1"
    exit 1
  fi
}

stop_pid_file() {
  local pid_file="$1"
  if [ -f "$pid_file" ]; then
    local pid
    pid="$(cat "$pid_file")"
    if kill -0 "$pid" >/dev/null 2>&1; then
      kill "$pid" >/dev/null 2>&1 || true
    fi
    rm -f "$pid_file"
  fi
}

ensure_secrets() {
  if [ ! -f secrets/aes-key.txt ]; then
    echo "Creating secrets/aes-key.txt"
    openssl rand -base64 32 > secrets/aes-key.txt
  fi

  if [ ! -f secrets/sensor-private-key.pem ]; then
    echo "Creating secrets/sensor-private-key.pem"
    openssl genrsa -out secrets/sensor-private-key.pem 2048
  fi

  if [ ! -f secrets/sensor-public-key.pem ]; then
    echo "Creating secrets/sensor-public-key.pem"
    openssl rsa -in secrets/sensor-private-key.pem -pubout -out secrets/sensor-public-key.pem
  fi
}

wait_for_url() {
  local url="$1"
  local name="$2"

  echo "Waiting for $name at $url"
  for _ in $(seq 1 60); do
    if curl -fsS "$url" >/dev/null 2>&1; then
      echo "$name is ready."
      return 0
    fi
    sleep 2
  done

  echo "$name did not become ready in time."
  return 1
}

require_cmd docker
require_cmd dotnet
require_cmd openssl
require_cmd curl

case "$MODE" in
  normal|malicious|dos|backend-only) ;;
  *)
    echo "Usage: $0 [normal|malicious|dos|backend-only]"
    exit 1
    ;;
esac

ensure_secrets

stop_pid_file "$LOG_DIR/monitoring-client.pid"
stop_pid_file "$LOG_DIR/sensor-client.pid"

echo "Starting Docker Compose backend..."
docker compose -f docker/docker-compose.yml up -d --build

wait_for_url "http://localhost:5095/health" "IngestionService"
wait_for_url "http://localhost:5100/health" "NotificationService"

if [ "$MODE" = "backend-only" ]; then
  echo "Backend is running."
  echo "API: http://localhost:5095"
  echo "Hub: http://localhost:5100/alarmHub"
  exit 0
fi

echo "Starting MonitoringClient..."
dotnet run --project src/MonitoringClient/MonitoringClient.csproj \
  > "$LOG_DIR/monitoring-client.log" 2>&1 &
echo "$!" > "$LOG_DIR/monitoring-client.pid"

SENSOR_ARGS=("http://localhost:5095")
if [ "$MODE" = "malicious" ]; then
  SENSOR_ARGS+=("--malicious-demo" "--malicious-offset" "60")
elif [ "$MODE" = "dos" ]; then
  SENSOR_ARGS+=("--dos-demo" "--dos-burst-count" "15")
fi

echo "Starting SensorClient in $MODE mode..."
dotnet run --project src/SensorClient/SensorClient.csproj -- "${SENSOR_ARGS[@]}" \
  > "$LOG_DIR/sensor-client.log" 2>&1 &
echo "$!" > "$LOG_DIR/sensor-client.pid"

echo
echo "Docker demo is running."
echo "Logs:"
echo "  tail -f logs/demo/sensor-client.log"
echo "  tail -f logs/demo/monitoring-client.log"
echo
echo "Useful checks:"
echo "  curl http://localhost:5095/api/sensors"
echo "  curl \"http://localhost:5095/api/readings/history?maxResults=10\""
echo "  curl \"http://localhost:5095/api/alarms/history?maxResults=10\""
echo "  curl http://localhost:5095/api/consensus/latest"
echo
echo "Stop local demo clients:"
echo "  ./scripts/stop-demo.sh"

