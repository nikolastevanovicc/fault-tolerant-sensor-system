#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LOG_DIR="$ROOT_DIR/logs/demo"

stop_pid_file() {
  local pid_file="$1"
  local name="$2"

  if [ ! -f "$pid_file" ]; then
    return 0
  fi

  local pid
  pid="$(cat "$pid_file")"

  if kill -0 "$pid" >/dev/null 2>&1; then
    echo "Stopping $name pid=$pid"
    kill "$pid" >/dev/null 2>&1 || true
  fi

  rm -f "$pid_file"
}

mkdir -p "$LOG_DIR"

stop_pid_file "$LOG_DIR/sensor-client.pid" "SensorClient"
stop_pid_file "$LOG_DIR/monitoring-client.pid" "MonitoringClient"
stop_pid_file "$LOG_DIR/ingestion-port-forward.pid" "IngestionService port-forward"
stop_pid_file "$LOG_DIR/notification-port-forward.pid" "NotificationService port-forward"

echo "Local demo processes stopped."
echo
echo "Docker backend, if running, can be stopped with:"
echo "  docker compose -f docker/docker-compose.yml down"
echo
echo "Minikube cluster, if running, can be stopped with:"
echo "  minikube stop"

