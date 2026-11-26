#Requires -Version 7
<#
  Levanta el stack completo y corre el flujo end-to-end de muestra:
  1) siembra transacciones vía el endpoint .NET (negocio + audit + outbox atómico)
  2) espera a que OutboxWorker las drene a la landing zone en LocalStack (S3)
  3) corre el job PySpark de ingesta bronze (idempotente por event_id)
  4) corre dbt (staging -> silver -> gold) con sus tests
  5) imprime conteos de bronze/silver/gold para verificar consistencia end-to-end
#>
param(
    [int]$EventCount = 20
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot/..

Write-Host "==> Levantando el stack (docker compose up -d)" -ForegroundColor Cyan
docker compose up -d --build

Write-Host "==> Esperando a que la Api responda en http://localhost:8080/health" -ForegroundColor Cyan
$ready = $false
for ($i = 0; $i -lt 30; $i++) {
    try {
        $response = Invoke-RestMethod -Uri "http://localhost:8080/health" -TimeoutSec 2
        if ($response.status -eq "healthy") { $ready = $true; break }
    } catch { Start-Sleep -Seconds 2 }
}
if (-not $ready) { throw "La Api no respondió a tiempo." }

Write-Host "==> Sembrando $EventCount transacciones de negocio" -ForegroundColor Cyan
for ($i = 1; $i -le $EventCount; $i++) {
    $body = @{ accountId = "ACC-$i"; amount = [math]::Round((Get-Random -Minimum 10 -Maximum 500) / 1.0, 2); type = "Deposit" } | ConvertTo-Json
    Invoke-RestMethod -Uri "http://localhost:8080/transactions" -Method Post -Body $body -ContentType "application/json" | Out-Null
}
Write-Host "    $EventCount transacciones registradas (negocio + audit + outbox, en una sola transacción cada una)."

Write-Host "==> Esperando a que OutboxWorker drene el Outbox hacia LocalStack/S3 (ciclo de polling ~3s)" -ForegroundColor Cyan
Start-Sleep -Seconds 10

Write-Host "==> Corriendo el job PySpark de ingesta bronze" -ForegroundColor Cyan
docker compose exec spark-iceberg python3 /home/iceberg/ingestion/bronze_ingest.py

Write-Host "==> Corriendo dbt (staging -> silver -> gold) + tests" -ForegroundColor Cyan
docker compose exec spark-iceberg dbt run --project-dir /home/iceberg/dbt_audit
docker compose exec spark-iceberg dbt test --project-dir /home/iceberg/dbt_audit

Write-Host "==> Listo. Verifica los objetos en LocalStack con 'aws --endpoint-url=http://localhost:4566 s3 ls s3://raw-landing --recursive' y revisa el Spark UI en http://localhost:4040" -ForegroundColor Green
