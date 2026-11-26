#Requires -Version 7
<#
  Demo de resiliencia (ver README, pregunta 03.3 y ADR-0001): mata el
  OutboxWorker a mitad de un lote, lo reinicia, y verifica que el conteo
  final en bronze.audit_logs coincide exactamente con lo que realmente pasó
  en SQL Server (AuditLog) -- cero pérdida -- y que ningún event_id quedó
  duplicado -- cero duplicación -- a pesar del at-least-once delivery.
  Pensado para correrse en vivo durante la defensa de la prueba.
#>
param(
    [int]$EventCount = 15,
    [string]$SaPassword = "YourStrong!Passw0rd"
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot/..

# Identificador de ESTA corrida: el cohorte se marca CHAOS-TEST-<run>-<i> para
# que la verificación no cuente eventos sembrados por corridas anteriores
# (SQL Server conserva su volumen entre reinicios del stack).
$RunId = Get-Date -Format "yyyyMMddHHmmss"
$Cohort = "CHAOS-TEST-$RunId"

function Invoke-Sql($query) {
    # `exec` sobre el contenedor de SQL Server ya corriendo (sqlcmd viene
    # dentro de esa imagen) en vez de crear un contenedor nuevo con
    # `compose run`: más rápido y sin depender del servicio sql-init.
    docker compose exec -T mssql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P $SaPassword -d TransactionalCore -Q $query
}

Write-Host "==> Sembrando $EventCount transacciones (marcadas $Cohort)" -ForegroundColor Cyan
for ($i = 1; $i -le $EventCount; $i++) {
    $body = @{ accountId = "$Cohort-$i"; amount = 1.00; type = "ChaosDrill" } | ConvertTo-Json
    Invoke-RestMethod -Uri "http://localhost:8080/transactions" -Method Post -Body $body -ContentType "application/json" | Out-Null
}

Write-Host "==> Deteniendo outbox-worker ANTES de que termine de drenar el lote (simula crash)" -ForegroundColor Yellow
Start-Sleep -Milliseconds 800
docker compose stop outbox-worker | Out-Null

Write-Host "==> Estado del Outbox mientras el worker está caído (deberían quedar filas Pending/Processing):" -ForegroundColor Yellow
Invoke-Sql "SELECT Status, COUNT(*) AS Cantidad FROM dbo.Outbox WHERE EventType = 'AuditEventPayload' GROUP BY Status"

Write-Host "==> Reiniciando outbox-worker (simula recuperación tras el crash)" -ForegroundColor Cyan
docker compose start outbox-worker | Out-Null

Write-Host "==> Esperando a que expire el lease de filas 'Processing' y se reclamen de nuevo (~35s)" -ForegroundColor Cyan
Start-Sleep -Seconds 35

Write-Host "==> Corriendo ingesta bronze para reflejar el resultado final" -ForegroundColor Cyan
docker compose exec spark-iceberg python3 /home/iceberg/ingestion/bronze_ingest.py

# La aserción va sobre el cohorte que sembró ESTA corrida (CHAOS-TEST-<run>-%), no
# sobre el total de las tablas: con la purga de retención activa (ADR-0006),
# AuditLog contiene solo la ventana caliente mientras bronze guarda el
# histórico completo, así que comparar totales daría un falso negativo.
Write-Host "==> Verificación 1: cero pérdida — los $EventCount eventos de esta prueba deben estar en ambos lados" -ForegroundColor Cyan
Invoke-Sql "SELECT COUNT(*) AS AuditLog_ChaosTest FROM dbo.AuditLog WHERE EntityId LIKE '$Cohort-%'"
docker compose exec spark-iceberg python3 /home/iceberg/ingestion/run_sql.py "SELECT count(*) AS bronze_chaos_test FROM lakehouse.bronze.audit_logs WHERE entity_id LIKE '$Cohort-%'"

Write-Host "==> Verificación 2: cero duplicados (ningún event_id debe repetirse en bronze.audit_logs)" -ForegroundColor Cyan
docker compose exec spark-iceberg python3 /home/iceberg/ingestion/run_sql.py "SELECT event_id, count(*) AS repeticiones FROM lakehouse.bronze.audit_logs GROUP BY event_id HAVING count(*) > 1"
Write-Host "    (una tabla vacía arriba = cero duplicados = at-least-once en la entrega + MERGE idempotente = effectively-once en el resultado)" -ForegroundColor Green
