#!/usr/bin/env bash
# Flujo end-to-end de muestra (equivalente a demo.ps1, para Linux/macOS):
#   1) siembra transacciones vía el endpoint .NET (negocio + audit + outbox atómico)
#   2) espera a que OutboxWorker las drene a la landing zone S3 (LocalStack)
#   3) corre el job PySpark de ingesta bronze (idempotente por event_id)
#   4) corre dbt (silver -> gold) con sus tests
set -euo pipefail

EVENT_COUNT="${1:-20}"
cd "$(dirname "$0")/.."

echo "==> Levantando el stack (docker compose up -d --build)"
docker compose up -d --build

echo "==> Esperando a que la Api responda en http://localhost:8080/health"
for _ in $(seq 1 30); do
    if curl -sf http://localhost:8080/health >/dev/null 2>&1; then
        break
    fi
    sleep 2
done
curl -sf http://localhost:8080/health >/dev/null || { echo "La Api no respondió a tiempo."; exit 1; }

echo "==> Sembrando $EVENT_COUNT transacciones de negocio"
for i in $(seq 1 "$EVENT_COUNT"); do
    curl -sf -X POST http://localhost:8080/transactions \
        -H "Content-Type: application/json" \
        -d "{\"accountId\":\"ACC-$i\",\"amount\":42.50,\"type\":\"Deposit\"}" >/dev/null
done
echo "    $EVENT_COUNT transacciones registradas (negocio + audit + outbox, en una sola transacción cada una)."

echo "==> Esperando a que OutboxWorker drene el Outbox hacia LocalStack/S3 (ciclo de polling ~3s)"
sleep 10

echo "==> Corriendo el job PySpark de ingesta bronze"
docker compose exec -T spark-iceberg python3 /home/iceberg/ingestion/bronze_ingest.py

echo "==> Corriendo dbt (silver -> gold) + tests"
docker compose exec -T spark-iceberg dbt run --project-dir /home/iceberg/dbt_audit
docker compose exec -T spark-iceberg dbt test --project-dir /home/iceberg/dbt_audit

echo "==> Listo. Inspecciona los objetos crudos con:"
echo "    docker compose exec localstack awslocal s3 ls s3://raw-landing --recursive"
