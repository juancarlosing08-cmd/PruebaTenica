# Guía de ejecución local (de cero a end-to-end)

> Runbook completo. Los comandos `docker` son idénticos en Windows, macOS y Linux; donde hay diferencia de shell se indican las dos formas. No depende de ninguna herramienta adicional ni de ninguna sesión de asistente — es exactamente lo que se ejecuta para la defensa de esta prueba.

## 0. Prerrequisitos

- **Docker Desktop** corriendo, con **~8 GB de RAM** disponibles (SQL Server y Spark son los pesados).
- Primer arranque: **5–10 min** (descarga de imágenes). Siguientes: ~1 min.

```bash
docker --version
docker compose version
```

## 1. Levantar el ambiente desde cero

```bash
cd docker
cp .env.example .env          # Windows PowerShell: copy .env.example .env
docker compose up -d --build
```

Atajo: `./scripts/demo.sh` (Linux/macOS) o `./scripts/demo.ps1` (Windows) hace esto y además recorre el flujo completo de los pasos 3.1 a 3.4.

Esto construye las 3 imágenes propias (`api`, `outbox-worker`, `spark-iceberg` con dbt horneado) y descarga 3 de terceros (`mssql`, `localstack`, `iceberg-rest`), levantando 8 contenedores en el orden correcto (2 de ellos, `sql-init` y `localstack-init`, son jobs de un solo uso que terminan solos). La primera vez tarda varios minutos (descarga de imágenes); las siguientes es casi instantáneo.

## 2. Verificar que todo quedó sano

```powershell
docker compose ps -a
```
Esperado: `mssql` y `localstack` en `(healthy)`; `sql-init` y `localstack-init` en `Exited (0)` (jobs de un solo uso — código 0 es éxito); el resto `Up`.

```powershell
Invoke-RestMethod http://localhost:8080/health
docker exec lakehouse-audit-poc-localstack-1 awslocal s3 ls
```
Esperado: `{"status":"healthy"}` y los buckets `raw-landing` y `lakehouse-warehouse`.

## 3. Recorrido completo, paso a paso

### Eje A — .NET + Outbox Pattern

```powershell
# Crear una transacción de negocio
Invoke-RestMethod -Uri "http://localhost:8080/transactions" -Method Post -Body '{"accountId":"TEST-1","amount":99.50,"type":"Deposit"}' -ContentType "application/json"

# Ver las 3 filas que esto generó en SQL Server (negocio + audit + outbox, 1 sola transacción)
docker exec lakehouse-audit-poc-mssql-1 /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "YourStrong!Passw0rd" -d TransactionalCore -Q "SELECT * FROM dbo.BusinessTransactions; SELECT * FROM dbo.AuditLog; SELECT Id, EventId, Status, Attempts FROM dbo.Outbox"

# Ver al worker publicando en vivo (Ctrl+C para salir)
docker logs -f lakehouse-audit-poc-outbox-worker-1
```

### Eje B (parte 1) — el "puente" S3 / LocalStack

```powershell
docker exec lakehouse-audit-poc-localstack-1 awslocal s3 ls s3://raw-landing --recursive
docker exec lakehouse-audit-poc-localstack-1 awslocal s3 cp s3://raw-landing/<key-vista-arriba> -
```

### Eje B (parte 2) — Spark + Iceberg

```powershell
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/bronze_ingest.py
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/run_sql.py "SELECT COUNT(*) FROM lakehouse.bronze.audit_logs"
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/run_sql.py "SELECT * FROM lakehouse.bronze.audit_logs"

# Inspección "al estilo Iceberg": historial de snapshots y archivos físicos
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/run_sql.py "SELECT * FROM lakehouse.bronze.audit_logs.snapshots"
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/run_sql.py "SELECT file_path, file_size_in_bytes FROM lakehouse.bronze.audit_logs.files"
```

> **Nota:** no usamos el CLI `spark-sql` suelto aquí a propósito — esa herramienta arranca con el catálogo `demo` pre-horneado por la imagen base, que apunta a servicios (`rest`, `minio`) que no existen en esta red. `run_sql.py` reutiliza la configuración real del catálogo `lakehouse` (la misma que usa `bronze_ingest.py`). Ver `lakehouse/ingestion/run_sql.py`.

Compactación (correr después de varias ingestas en micro-lotes, para ver bajar la cantidad de archivos pequeños):
```powershell
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/compaction.py
```

### Eje B (parte 3) — dbt

dbt corre DENTRO del contenedor `spark-iceberg` (método `session` de dbt-spark — ver `docs/adr/0003-motor-dbt-local.md`, addendum). No existe un contenedor `dbt` separado.

```powershell
docker exec lakehouse-audit-poc-spark-iceberg-1 dbt debug --project-dir /home/iceberg/dbt_audit
docker exec lakehouse-audit-poc-spark-iceberg-1 dbt run --project-dir /home/iceberg/dbt_audit
docker exec lakehouse-audit-poc-spark-iceberg-1 dbt test --project-dir /home/iceberg/dbt_audit

docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/run_sql.py "SELECT * FROM lakehouse.silver.silver_audit_logs"
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/run_sql.py "SELECT * FROM lakehouse.gold.gold_audit_daily_summary"
```

### Ciclo de vida: la purga en SQL Server (cierra el Eje A)

> Va al final del recorrido a propósito: para demostrar que el dato *sale* de SQL Server pero *sigue* consultable, primero tiene que estar ingestado en el lakehouse (pasos anteriores).

Esta es la pieza que cierra el problema de negocio del enunciado (ver `docs/adr/0006-retencion-y-purga-sql-server.md`). Para verla sin esperar 30 días, se insertan eventos "viejos" y se usan ventanas de retención chicas.

```powershell
# 1) Insertar un evento con fecha de hace 3 días (simula dato frío ya offloadeado)
docker exec lakehouse-audit-poc-mssql-1 /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "YourStrong!Passw0rd" -d TransactionalCore -Q "DECLARE @id UNIQUEIDENTIFIER = NEWID(); DECLARE @ts DATETIMEOFFSET = DATEADD(day,-3,SYSDATETIMEOFFSET()); DECLARE @iso NVARCHAR(40) = CONVERT(NVARCHAR(40), @ts, 127); INSERT INTO dbo.AuditLog (EventId,EntityType,EntityId,Action,Detail,OccurredAtUtc) VALUES (@id,'BusinessTransaction','COLD-1','Deposit','dato frio',@ts); INSERT INTO dbo.Outbox (EventId,EventType,Payload,OccurredAtUtc,Status,Attempts) VALUES (@id,'AuditEventPayload','{\"event_id\":\"'+CAST(@id AS NVARCHAR(50))+'\",\"entity_type\":\"BusinessTransaction\",\"entity_id\":\"COLD-1\",\"action\":\"Deposit\",\"detail\":\"dato frio\",\"occurred_at_utc\":\"'+@iso+'\",\"schema_version\":1}',@ts,0,0);"

# 2) Dejar que se publique e ingeste al lakehouse
Start-Sleep -Seconds 8
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/bronze_ingest.py

# 3) Reiniciar el worker con ventanas chicas -> dispara la purga al arrancar
$env:RETENTION_AUDIT_DAYS="2"; $env:RETENTION_OUTBOX_DAYS="1"
docker compose up -d --build outbox-worker
Start-Sleep -Seconds 10
docker logs lakehouse-audit-poc-outbox-worker-1 | Select-String "Retención"

# 4) El dato ya NO está en SQL Server...
docker exec lakehouse-audit-poc-mssql-1 /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "YourStrong!Passw0rd" -d TransactionalCore -Q "SELECT COUNT(*) AS EnSqlServer FROM dbo.AuditLog WHERE EntityId='COLD-1'"

# 5) ...pero SIGUE consultable en el lakehouse
docker exec lakehouse-audit-poc-spark-iceberg-1 python3 /home/iceberg/ingestion/run_sql.py "SELECT entity_id, occurred_at_utc FROM lakehouse.silver.silver_audit_logs WHERE entity_id='COLD-1'"
```

Resultado esperado: paso 4 devuelve `0`, paso 5 devuelve la fila. **El dato dejó de pesar en el motor transaccional sin dejar de existir para auditoría** — eso es el ciclo de vida completo en una demo de 30 segundos.

### Demo de resiliencia (para la defensa en vivo)

```bash
./scripts/chaos-replay.sh      # Linux / macOS
./scripts/chaos-replay.ps1     # Windows PowerShell
```

Verifica que los eventos sembrados por la prueba estén completos en el lakehouse (cero pérdida) y que ningún `event_id` se haya duplicado, pese a que la entrega es at-least-once.

## 4. Apagar / reiniciar limpio

```powershell
docker compose down       # apaga los contenedores, conserva los datos
docker compose down -v    # apaga TODO y borra los datos -- arranque 100% de cero
```

## 5. Checklist de depuración

| Síntoma | Dónde mirar |
|---|---|
| Un contenedor no queda `Up` | `docker compose ps -a` (revisa el exit code) |
| No sé por qué falló | `docker compose logs <servicio>` |
| La Api no responde | `docker logs lakehouse-audit-poc-api-1` — casi siempre es la cadena de conexión a `mssql` |
| El worker no publica nada | `docker logs -f lakehouse-audit-poc-outbox-worker-1` — debe decir "Reclamados N eventos" |
| Spark no encuentra la tabla | ¿corriste `bronze_ingest.py` al menos una vez? La tabla se crea ahí (`CREATE TABLE IF NOT EXISTS`) |
| dbt no conecta | `docker exec lakehouse-audit-poc-spark-iceberg-1 dbt debug --project-dir /home/iceberg/dbt_audit` — revisa que `profiles.yml` tenga `method: session` (no `thrift`, ver ADR-0003) |

## 6. Decisiones que se tomaron construyendo esto (y por qué el repo quedó así)

Durante la primera ejecución real contra Docker (no solo la validación de sintaxis), aparecieron 6 problemas que no eran visibles en el diseño en papel — se resolvieron y quedaron documentados porque son exactamente el tipo de criterio que esta prueba evalúa:

1. **No existe la imagen `mssql-tools18` suelta en MCR** — `sqlcmd` ya viene empaquetado dentro de la propia imagen `mssql/server`. El servicio `sql-init` reusa esa misma imagen.
2. **`bin/`/`obj/` de Windows contaminaban el build de Docker** — al compilar localmente con `dotnet build` antes de dockerizar, esas carpetas quedan con rutas absolutas de Windows; si se copian al contexto del build, `dotnet publish --no-restore` falla dentro del contenedor Linux. Se agregó `src/dotnet/.dockerignore`.
3. **MinIO y LocalStack `latest` dejaron de ser gratuitos en 2025-2026** — ver `docs/adr/0005-minio-retirado-localstack.md`. Se migró a LocalStack fijado en la versión `3.8.1`.
4. **La imagen `tabulario/spark-iceberg` no trae el conector genérico de Hadoop (`hadoop-aws`/`S3AFileSystem`)**, solo el `S3FileIO` propio de Iceberg. `bronze_ingest.py` originalmente leía la landing zone con `spark.read.json("s3a://...")`, que sí necesita ese conector — falló con `ClassNotFoundException`. Se reescribió para leer con `boto3` directamente (ver `lakehouse/ingestion/bronze_ingest.py`) y se agregó `lakehouse/ingestion/Dockerfile` para hornear `boto3` en la imagen.
5. **El CLI `spark-sql` suelto no sirve para consultar nuestras tablas** — usa el catálogo `demo` pre-horneado por la imagen base (apunta a servicios `rest`/`minio` que no existen en esta red). Se agregó `run_sql.py` para consultar siempre con la configuración real del catálogo `lakehouse`, y además un `spark-defaults.conf` propio (ver `lakehouse/ingestion/spark-defaults.conf`) para que ese catálogo quede disponible a nivel de archivo, no solo vía código Python.
6. **`dbt-spark` con método `thrift` falla por un bug del metastore Derby embebido de esa imagen**, y el catálogo REST liviano que usamos no soporta el endpoint de "Views" de Iceberg. Se migró a método `session` (sin red, mismo mecanismo que ya usan los scripts de ingesta) y se eliminó el contenedor `dbt` separado — ahora corre dentro de `spark-iceberg`. Ver `docs/adr/0003-motor-dbt-local.md` (addendum).

Ninguno de estos seis es un error de diseño — son el tipo de fricción real que aparece siempre al pasar de "el diagrama tiene sentido" a "esto corre de verdad", y es intencional dejarlos documentados en vez de ocultarlos.

### Y tres hallazgos propios, de una revisión crítica posterior

Las seis fricciones de arriba las destapó la ejecución. Después, con el stack ya funcionando end-to-end, se hizo una revisión buscando lo que buscaría un revisor senior — y aparecieron tres cosas que el "funciona" ocultaba: una **pérdida silenciosa de datos** en el watermark incremental de `silver`, un **`compaction.py` roto** la primera vez que se ejecutó de verdad, y el hecho de que **el problema de negocio del enunciado seguía sin resolverse** (se copiaba al lakehouse pero nada purgaba SQL Server). Están documentados con su evidencia y corrección en el README, sección "Eje D — Revisión crítica del propio entregable", y en `docs/adr/0006`.
