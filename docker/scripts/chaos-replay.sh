#!/usr/bin/env bash
# Demo de resiliencia (equivalente a chaos-replay.ps1, para Linux/macOS).
# Mata el OutboxWorker a mitad de un lote, lo reinicia, y verifica que:
#   - el conteo final en bronze.audit_logs coincide con AuditLog de SQL Server (cero pérdida)
#   - ningún event_id quedó duplicado (cero duplicación, pese al at-least-once)
# Ver README "Resiliencia & consistencia" y docs/adr/0001-outbox-vs-cdc.md.
set -euo pipefail

EVENT_COUNT="${1:-15}"
SA_PASSWORD="${MSSQL_SA_PASSWORD:-YourStrong!Passw0rd}"
cd "$(dirname "$0")/.."

# Identificador de ESTA corrida: el cohorte se marca CHAOS-TEST-<run>-<i> para
# que la verificación no cuente eventos sembrados por corridas anteriores
# (SQL Server conserva su volumen entre reinicios del stack).
COHORT="CHAOS-TEST-$(date +%Y%m%d%H%M%S)"

invoke_sql() {
    docker compose exec -T mssql /opt/mssql-tools18/bin/sqlcmd \
        -C -S localhost -U sa -P "$SA_PASSWORD" -d TransactionalCore -Q "$1"
}

echo "==> Sembrando $EVENT_COUNT transacciones (marcadas $COHORT)"
for i in $(seq 1 "$EVENT_COUNT"); do
    curl -sf -X POST http://localhost:8080/transactions \
        -H "Content-Type: application/json" \
        -d "{\"accountId\":\"$COHORT-$i\",\"amount\":1.00,\"type\":\"ChaosDrill\"}" >/dev/null
done

echo "==> Deteniendo outbox-worker ANTES de que termine de drenar el lote (simula crash)"
sleep 1
docker compose stop outbox-worker >/dev/null

echo "==> Estado del Outbox mientras el worker está caído (0=Pending, 1=Processing, 2=Processed):"
invoke_sql "SELECT Status, COUNT(*) AS Cantidad FROM dbo.Outbox GROUP BY Status"

echo "==> Reiniciando outbox-worker (simula recuperación tras el crash)"
docker compose start outbox-worker >/dev/null

echo "==> Esperando a que expire el lease de filas 'Processing' y se reclamen de nuevo (~35s)"
sleep 35

echo "==> Corriendo ingesta bronze para reflejar el resultado final"
docker compose exec -T spark-iceberg python3 /home/iceberg/ingestion/bronze_ingest.py

# La aserción va sobre el cohorte que sembró ESTA corrida (CHAOS-TEST-<run>-%), no
# sobre el total de las tablas: con la purga de retención activa (ADR-0006),
# AuditLog contiene solo la ventana caliente mientras bronze guarda el
# histórico completo, así que comparar totales daría un falso negativo.
echo "==> Verificación 1: cero pérdida — los $EVENT_COUNT eventos de esta prueba deben estar en ambos lados"
invoke_sql "SELECT COUNT(*) AS AuditLog_ChaosTest FROM dbo.AuditLog WHERE EntityId LIKE '$COHORT-%'"
docker compose exec -T spark-iceberg python3 /home/iceberg/ingestion/run_sql.py \
    "SELECT count(*) AS bronze_chaos_test FROM lakehouse.bronze.audit_logs WHERE entity_id LIKE '$COHORT-%'"

echo "==> Verificación 2: cero duplicados (ningún event_id repetido en bronze.audit_logs)"
docker compose exec -T spark-iceberg python3 /home/iceberg/ingestion/run_sql.py \
    "SELECT event_id, count(*) AS repeticiones FROM lakehouse.bronze.audit_logs GROUP BY event_id HAVING count(*) > 1"
echo "    (tabla vacía arriba = cero duplicados = at-least-once en la entrega + MERGE idempotente = effectively-once)"
