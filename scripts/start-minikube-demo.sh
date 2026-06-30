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

start_port_forward() {
  local service_name="$1"
  local local_port="$2"
  local remote_port="$3"
  local log_file="$4"
  local pid_file="$5"

  stop_pid_file "$pid_file"
  : > "$log_file"

  kubectl port-forward "service/$service_name" "$local_port:$remote_port" \
    > "$log_file" 2>&1 &
  echo "$!" > "$pid_file"
}

wait_for_forwarded_url() {
  local url="$1"
  local name="$2"
  local service_name="$3"
  local local_port="$4"
  local remote_port="$5"
  local log_file="$6"
  local pid_file="$7"

  echo "Waiting for $name at $url"
  for _ in $(seq 1 60); do
    if curl -fsS "$url" >/dev/null 2>&1; then
      echo "$name is ready."
      return 0
    fi

    if [ ! -f "$pid_file" ] || ! kill -0 "$(cat "$pid_file")" >/dev/null 2>&1; then
      echo "$name port-forward stopped; restarting it."
      start_port_forward "$service_name" "$local_port" "$remote_port" "$log_file" "$pid_file"
    fi

    sleep 2
  done

  echo "$name did not become ready in time."
  return 1
}

dump_minikube_debug() {
  echo
  echo "Debug info:"
  echo "-----------"
  kubectl get pods,svc,ingress || true

  echo
  echo "IngestionService logs:"
  kubectl logs deployment/ingestion-service --tail=120 || true

  echo
  echo "NotificationService logs:"
  kubectl logs deployment/notification-service --tail=80 || true

  echo
  echo "Ingestion port-forward log:"
  sed -n '1,160p' "$LOG_DIR/ingestion-port-forward.log" || true

  echo
  echo "Notification port-forward log:"
  sed -n '1,160p' "$LOG_DIR/notification-port-forward.log" || true
}

wait_for_postgres() {
  echo "Waiting for PostgreSQL deployment..."
  kubectl rollout status deployment/postgres --timeout=180s

  echo "Waiting for PostgreSQL to accept connections..."
  for _ in $(seq 1 60); do
    if kubectl exec deployment/postgres -- pg_isready -U snus -d snus_sensor_monitoring >/dev/null 2>&1; then
      echo "PostgreSQL is ready."
      return 0
    fi
    sleep 2
  done

  echo "PostgreSQL did not become ready in time."
  return 1
}

require_cmd minikube
require_cmd kubectl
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
stop_pid_file "$LOG_DIR/ingestion-port-forward.pid"
stop_pid_file "$LOG_DIR/notification-port-forward.pid"

echo "Starting Minikube..."
minikube start

echo "Enabling ingress addon..."
minikube addons enable ingress

echo "Building images inside Minikube Docker daemon..."
eval "$(minikube docker-env)"
docker build -t snus-ingestion-service:latest -f docker/IngestionService.Dockerfile .
docker build -t snus-consensus-service:latest -f docker/ConsensusService.Dockerfile .
docker build -t snus-notification-service:latest -f docker/NotificationService.Dockerfile .

echo "Creating Kubernetes secret..."
kubectl delete secret snus-crypto-secrets --ignore-not-found
kubectl create secret generic snus-crypto-secrets \
  --from-file=aes-key.txt=secrets/aes-key.txt \
  --from-file=sensor-public-key.pem=secrets/sensor-public-key.pem

echo "Applying PostgreSQL manifest first..."
kubectl apply -f k8s/postgres.yaml
wait_for_postgres

echo "Applying application manifests..."
kubectl apply -f k8s/notification.yaml
kubectl apply -f k8s/ingestion.yaml
kubectl apply -f k8s/consensus.yaml
kubectl apply -f k8s/ingress.yaml

echo "Restarting application deployments to use the latest local images and secret..."
kubectl rollout restart deployment/notification-service
kubectl rollout restart deployment/ingestion-service
kubectl rollout restart deployment/consensus-service

echo "Waiting for deployments..."
kubectl rollout status deployment/notification-service --timeout=180s
kubectl rollout status deployment/ingestion-service --timeout=180s
kubectl rollout status deployment/consensus-service --timeout=180s

echo "Starting local port forwards..."
start_port_forward \
  "ingestion-service" \
  "5095" \
  "8080" \
  "$LOG_DIR/ingestion-port-forward.log" \
  "$LOG_DIR/ingestion-port-forward.pid"

start_port_forward \
  "notification-service" \
  "5100" \
  "8080" \
  "$LOG_DIR/notification-port-forward.log" \
  "$LOG_DIR/notification-port-forward.pid"

if ! wait_for_forwarded_url \
  "http://localhost:5095/health" \
  "IngestionService" \
  "ingestion-service" \
  "5095" \
  "8080" \
  "$LOG_DIR/ingestion-port-forward.log" \
  "$LOG_DIR/ingestion-port-forward.pid"; then
  dump_minikube_debug
  exit 1
fi

if ! wait_for_forwarded_url \
  "http://localhost:5100/health" \
  "NotificationService" \
  "notification-service" \
  "5100" \
  "8080" \
  "$LOG_DIR/notification-port-forward.log" \
  "$LOG_DIR/notification-port-forward.pid"; then
  dump_minikube_debug
  exit 1
fi

if [ "$MODE" = "backend-only" ]; then
  echo "Minikube backend is running through local port forwards."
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
echo "Minikube demo is running."
echo "Logs:"
echo "  tail -f logs/demo/sensor-client.log"
echo "  tail -f logs/demo/monitoring-client.log"
echo "  tail -f logs/demo/ingestion-port-forward.log"
echo "  tail -f logs/demo/notification-port-forward.log"
echo
echo "Useful checks:"
echo "  kubectl get pods,svc,ingress"
echo "  curl http://localhost:5095/api/sensors"
echo "  curl \"http://localhost:5095/api/readings/history?maxResults=10\""
echo "  curl \"http://localhost:5095/api/alarms/history?maxResults=10\""
echo "  curl http://localhost:5095/api/consensus/latest"
echo
echo "Stop local demo clients and port-forwards:"
echo "  ./scripts/stop-demo.sh"
