# Lakehouse de Retención de Auditoría — Prueba Técnica (.NET 8 + Python/Spark/Iceberg/dbt)

> Sacar los logs de auditoría e hiper-logs de un core transaccional .NET 8 + SQL Server hacia un Lakehouse (Iceberg + dbt + Glue) — sin bloqueo transaccional, sin pérdida de eventos, y **retirando efectivamente el dato frío del motor relacional**.

**Punto de entrada.** Este documento se puede leer y ejecutar solo. Para profundizar: `/docs/adr` tiene una ADR por cada decisión con su tabla de trade-offs, `docs/guia-ejecucion-local.md` es el runbook paso a paso con comandos de inspección, y `docs/ia-usage.md` es la bitácora auditable de uso de IA.

## Resumen ejecutivo

El core transaccional (`TransactionalCore.Api`) escribe negocio + audit log + un evento de **Outbox** en una sola transacción de SQL Server. Un proceso separado (`TransactionalCore.OutboxWorker`) drena ese Outbox hacia una landing zone S3 de forma asíncrona. Desde ahí, un job PySpark hace `MERGE INTO` idempotente sobre una tabla **Apache Iceberg** particionada por día, con compactación programada. **dbt** gobierna las transformaciones declarativas (staging → silver → gold) con tests de calidad y de reconciliación entre capas. Un **catálogo Iceberg REST** (stand-in local de AWS Glue Data Catalog) permite que todo ese modelo migre a AWS cambiando configuración, no código. Finalmente, un **worker de retención** purga de SQL Server la auditoría fría — pero **solo la que está confirmada en el lakehouse** — cerrando el ciclo de vida del dato.

## Diagrama de arquitectura

```mermaid
flowchart LR
    subgraph NET["Core transaccional (.NET 8)"]
        API["TransactionalCore.Api<br/>POST /transactions"]
        SQL[("SQL Server<br/>BusinessTransactions · AuditLog · Outbox")]
        WORKER["OutboxPublisherWorker<br/>(proceso separado)"]
        RETENTION["AuditRetentionWorker<br/>purga ventana fría"]
        API -->|"1 sola transacción EF Core"| SQL
        SQL -->|"polling UPDLOCK/READPAST"| WORKER
        RETENTION -->|"borra SOLO lo confirmado<br/>en el lakehouse"| SQL
    end

    subgraph LAKE["Lakehouse (Python)"]
        S3[("LocalStack / S3<br/>raw-landing/")]
        SPARK["PySpark<br/>bronze_ingest.py + compaction.py"]
        ICEBERG[("Apache Iceberg<br/>bronze.audit_logs")]
        CATALOG["Iceberg REST Catalog<br/>(stand-in de AWS Glue Data Catalog)"]
        DBT["dbt<br/>silver → gold + tests"]
        WORKER -->|"evento JSON, key = event_id"| S3
        S3 --> SPARK
        SPARK -->|"MERGE INTO por event_id"| ICEBERG
        CATALOG -.->|"resuelve metadata.json"| ICEBERG
        ICEBERG --> DBT
    end

    DBT --> BI["Consumo analítico / cumplimiento"]
```

## Cómo ejecutarlo

### Prerrequisitos

- **Docker Desktop** corriendo (Windows/macOS/Linux). Único requisito: todo lo demás vive en contenedores.
- **~8 GB de RAM** disponibles para Docker (SQL Server + Spark son los pesados).
- **Primer arranque: 5–10 min** (descarga de imágenes). Arranques siguientes: ~1 min.

### Arranque

```bash
cd docker
cp .env.example .env          # Windows PowerShell: copy .env.example .env
docker compose up -d --build
```

### Flujo end-to-end completo

```bash
# Linux / macOS
./scripts/demo.sh
./scripts/chaos-replay.sh

# Windows PowerShell
./scripts/demo.ps1
./scripts/chaos-replay.ps1
```

`demo.sh/.ps1` siembra transacciones, espera el drenado del Outbox, corre la ingesta PySpark, y ejecuta `dbt run` + `dbt test`. `chaos-replay.sh/.ps1` mata el worker a mitad de un lote y demuestra cero pérdida / cero duplicados.

### Qué deberías ver (criterio de éxito)

| Paso | Salida esperada |
|---|---|
| `docker compose ps -a` | `mssql` y `localstack` en `(healthy)`; `sql-init` y `localstack-init` en `Exited (0)` (son jobs de un solo uso: código 0 = éxito); el resto `Up` |
| `curl http://localhost:8080/health` | `{"status":"healthy"}` |
| Ingesta PySpark | `bronze.audit_logs ahora tiene N filas (post-merge)` |
| `dbt run` | `Completed successfully ... PASS=2` |
| `dbt test` | `PASS=9 WARN=0 ERROR=0` (incluye el test de reconciliación entre capas) |
| `chaos-replay` | `AuditLog_ChaosTest` (SQL Server) == `bronze_chaos_test` (Iceberg), y la tabla de duplicados **vacía** |

El runbook completo, con cada comando de inspección (ver el JSON en S3, los snapshots de Iceberg, los archivos físicos, la demo de retención) está en **`docs/guia-ejecucion-local.md`**.

### Servicios

`mssql` + `api` + `outbox-worker` (Eje A), `localstack` + `iceberg-rest` + `spark-iceberg` (Eje B; dbt corre dentro de `spark-iceberg`), más dos jobs de inicialización que corren una vez y terminan (`sql-init`, `localstack-init`). Sin Kafka, sin Trino, sin orquestador, sin contenedor dedicado a dbt.

> **Estado de validación:** el stack se levantó y probó end-to-end contra Docker real desde cero (`docker compose down -v` + `up --build`): 8 servicios sanos, flujo .NET → Outbox → S3 → Spark/Iceberg → dbt verificado, `dbt test` 9/9, chaos-replay con cero pérdida y cero duplicados, purga de retención verificada, y `dotnet build`/`dotnet test` (5/5) en verde. Las fricciones reales encontradas en el camino están documentadas en `docs/guia-ejecucion-local.md` §6.

## Estructura del repositorio

```
/src/dotnet                   Solución .NET 8
  TransactionalCore.Api         Minimal API: POST /transactions (negocio+audit+outbox atómico)
  TransactionalCore.OutboxWorker  2 BackgroundService: publicador + retención
  TransactionalCore.Infrastructure  EF Core, repos, S3LandingWriter, serialización
  TransactionalCore.Domain / .Tests
/lakehouse
  /ingestion       bronze_ingest.py · compaction.py · run_sql.py · spark_session.py
                   Dockerfile (Spark+Iceberg+dbt+boto3) · spark-defaults.conf
  /dbt_audit       models/{staging,silver,gold} · tests/ (reconciliación) · macros/
/docker            docker-compose.yml · sql-init/ · scripts/{demo,chaos-replay}.{ps1,sh}
/docs
  /adr             6 ADRs — una por decisión, con tabla de alternativas descartadas
  guia-ejecucion-local.md   Runbook completo + checklist de depuración + fricciones reales
  ia-usage.md               Bitácora de prompts/correcciones de IA
```

## Eje A — Delimitación & Offloading (.NET 8)

**Mecanismo elegido: Outbox Pattern** (comparativa completa contra CDC y buffer asíncrono en `docs/adr/0001-outbox-vs-cdc.md`).

`TransactionIngestionService` agrega la fila de negocio, el `AuditLogEntry` y el `OutboxMessage` al mismo `DbContext` y los confirma con un único `SaveChangesAsync` — la atomicidad la garantiza el motor transaccional, sin 2PC ni colas en el camino crítico. `OutboxPublisherWorker` es un **proceso separado** que reclama lotes con `UPDLOCK, READPAST` (no bloquea al core), publica a S3 usando `event_id` como clave idempotente, y solo marca `Processed` tras el ACK de escritura.

**Nota de diseño:** el claim no lleva `ORDER BY` — la entrega **no garantiza orden**, y es deliberado. El orden de los eventos lo determina `occurred_at_utc` (dato del evento), no el orden de entrega; exigir FIFO añadiría contención sin beneficio para un log de auditoría. Esa decisión es justamente la que obliga a que el watermark incremental de dbt vaya sobre el tiempo de llegada (ver Eje B).

### Ciclo de vida del dato (lo que cierra el problema de negocio)

Offloading sin purga es solo copiar: las tablas seguirían creciendo. `AuditRetentionWorker` aplica la política con tres invariantes (detalle en `docs/adr/0006-retencion-y-purga-sql-server.md`):

1. **Solo borra lo confirmado** — `INNER JOIN Outbox ... AND Status = Processed`. Si el evento no llegó al lakehouse, no se toca. La purga nunca se adelanta al offloading.
2. **Orden fijo: `AuditLog` y después `Outbox`** — la fila `Processed` del Outbox *es* la prueba del offload; borrarla primero destruiría esa prueba.
3. **`DELETE TOP (@batchSize)` en lotes** — un borrado masivo escalaría el lock a tabla y haría crecer el log de golpe: la limpieza se volvería el incidente que se quería evitar.

Resultado verificado: SQL Server mantiene la ventana caliente (30 días por defecto, configurable), el lakehouse mantiene el histórico completo, y un evento purgado de SQL Server **sigue consultable en Iceberg**.

### Principios SOLID aplicados (y por qué importan aquí)

| Principio | Dónde | Por qué |
|---|---|---|
| **SRP** | `IOutboxRepository` / `IRawLandingWriter` / `IEventSerializer` / `IAuditRetentionRepository` separadas | Cada una cambia por una razón distinta: almacenamiento transaccional, destino de publicación, contrato del evento, política de retención. |
| **SRP a nivel de proceso** | `OutboxPublisherWorker` y `AuditRetentionWorker` son dos `BackgroundService` independientes | Un bug en la purga no puede frenar el offloading, y viceversa. Ritmos distintos (continuo por evento vs. periódico por ventana). |
| **DIP** | El worker depende de `IRawLandingWriter`, no de `AmazonS3Client` | **Se probó solo:** migrar de MinIO a LocalStack (ADR-0005) no requirió tocar una línea del worker ni de sus tests — únicamente configuración. |
| **OCP** | Nuevos tipos de evento extienden `AuditEventPayload`/el serializador | El loop de polling no sabe qué forma tiene el payload; solo lo mueve. |
| **Options pattern** | `LandingZoneOptions`, `OutboxWorkerOptions`, `RetentionOptions` | Cero configuración hardcodeada: batch, lease, ventanas de retención, credenciales — todo por entorno. |

## Eje B — Diseño de Data Lakehouse (Iceberg + dbt + Glue)

- **Particionamiento:** oculto (`days(occurred_at_utc)`), sin columnas derivadas físicas — evita el partition explosion de combinar alta cardinalidad (tenant/entidad) con partición diaria. Alternativa descartada en `docs/adr/0004`.
- **Compactación (small files problem):** `compaction.py` corre `rewrite_data_files` (bin-packing ~256 MB) + `expire_snapshots`, como job **separado** de la ingesta en micro-lotes que es la que genera los archivos pequeños.
- **ACID:** cada `MERGE INTO` y cada `rewrite_data_files` es un snapshot atómico — ningún lector ve estado parcial, ni archivos a medio compactar.
- **Evolución de esquema:** aditiva, sin reescribir histórico, porque Iceberg identifica columnas por ID interno y no por posición física. `AuditEventPayload` lleva `schema_version` para versionar el contrato desde el origen.
- **Retención de snapshots ≠ retención del dato:** `expire_snapshots` poda metadata de versiones viejas de la tabla; **no borra filas**. El dato histórico permanece. Distinción importante y fácil de confundir.
- **Watermark incremental sobre el tiempo de llegada, no el de negocio:** `silver` filtra por `ingested_at_utc`, no por `occurred_at_utc`. Un evento reprocesado tras una caída del worker llega *después* pero con fecha de negocio *anterior*; con un watermark sobre `occurred_at_utc` quedaría excluido para siempre. Esto no es teórico: **era un bug real de este repo, detectado y corregido en la revisión previa a la entrega** (ver más abajo), y hoy lo previene un test automático.
- **Responsabilidad PySpark vs. dbt:** PySpark es dueño de lo imperativo/operativo (leer semi-estructurado, deduplicar, particionar, compactar). dbt es dueño de lo declarativo (tipado de negocio, agregados de cumplimiento, tests, documentación de linaje versionada en SQL).
- **Catálogo (Glue vs. REST local):** misma interfaz pluggable; migrar a Glue real es cambiar `catalog-impl`/`uri`, no el modelo (`docs/adr/0002`).
- **Motor de dbt:** `dbt-spark` método `session` dentro del contenedor Spark — no `dbt-glue` (inviable offline), no Trino (rompe el minimalismo), no `thrift` (el Thrift Server de la imagen choca con su metastore Derby embebido; ver `docs/adr/0003`, addendum).

## Eje C — Uso orquestado de IA

Bitácora completa en **`docs/ia-usage.md`**, organizada por **modo de falla** — porque la IA se equivoca de maneras distintas y cada una se detecta distinto:

| Modo de falla | Ejemplo en esta prueba | Qué lo detecta |
|---|---|---|
| Respuesta genérica "de manual" | CDC propuesto por ser la respuesta más citada, sin validar las restricciones del enunciado | Leer el enunciado con la respuesta al lado |
| Alucinación | La imagen `mcr.microsoft.com/mssql-tools18`, que **no existe** | El primer `docker compose up` real |
| Supuesto no verificado del entorno | Asumir que la imagen de Spark trae el conector `hadoop-aws` | Ejecutar el job, no leerlo |
| Conocimiento obsoleto | MinIO y LocalStack `latest` como opciones gratuitas (dejaron de serlo) | `docker pull` real |
| **Error de lógica que pasa los tests** | Watermark sobre `occurred_at_utc`: descartaba eventos tardíos en silencio | Diseñar el caso adversarial a propósito |
| **Omisión silenciosa de un requisito** | Offloading completo sin purgar SQL Server: el problema de negocio seguía intacto | Releer el enunciado contra el entregable terminado |

### Prompts clave y qué se decidió en cada uno

| Prompt (literal) | Qué respondió la IA | Corrección / decisión |
|---|---|---|
| *"¿Cómo desacoplo el log de auditoría de SQL Server sin bloquear la transacción de negocio?"* | CDC nativo de SQL Server, la opción "de facto" | Descartado: exige SQL Server Agent y acopla el lakehouse al formato interno de change-tracking. Se eligió **Outbox Pattern** con un contrato de evento versionado (ADR-0001) |
| *"Diseña el pipeline de transformación con dbt sobre Iceberg usando Glue, dockerizado localmente"* | Adapter `dbt-glue` | Inviable offline (lanza Glue Interactive Sessions reales). Se usó `dbt-spark`, y se identificó que lo que Glue reemplaza en AWS es el **catálogo**, no el motor (ADR-0002/0003) |
| *"Propón el particionamiento para la tabla de auditoría en Iceberg"* | Partición física por `tenant_id` + `event_date` | Habría causado el *small files problem* que se pedía evitar. Se dejó partición oculta `days(occurred_at_utc)` + compactación (ADR-0004) |
| *"ok ya funciono ya avance pero ahora estoy teniendo el siguiente error"* + stack trace de `S3AFileSystem not found` | Había asumido que la imagen de Spark traía `hadoop-aws` | En vez de descargar jars de Maven en cada arranque, la landing zone se lee con `boto3` y se pasa a Spark en memoria |
| *"quiero que realices una revisión detallada de todo lo que se construyó, si las decisiones que se tomaron fueron las acertadas para la prueba, y también si solo con el README tenemos para que el revisor ejecute y pueda calificar todo"* | Con todo en verde, encontró una pérdida silenciosa de datos en `silver`, `compaction.py` roto y la purga de SQL Server ausente | Watermark sobre `ingested_at_utc` + test de reconciliación, corte literal en `compaction.py`, y `AuditRetentionWorker` (ADR-0006). Ver Eje D |

Otros errores no vinieron de un prompt puntual sino de la ejecución real: la imagen inexistente `mssql-tools18` y MinIO/LocalStack `latest` ya no gratuitos (ADR-0005). El detalle de cada caso está en `docs/ia-usage.md`.

Las dos últimas filas de la tabla de modos de falla son las que importan: **ninguna se detecta revisando código ni mirando tests verdes.** Las encontró un prompt explícito de revisión adversarial — ver el Eje D abajo y la fase 3 de la bitácora.

## Eje D — Revisión crítica del propio entregable

Antes de entregar, se revisó el repo buscando lo que un revisor senior buscaría. Se encontraron y corrigieron tres cosas que el "funciona end-to-end" ocultaba:

| Hallazgo | Evidencia | Corrección |
|---|---|---|
| **Pérdida silenciosa de datos en `silver`** | Un evento tardío quedaba en bronze y nunca en silver (`bronze=24 / silver=23`), con `dbt run` y `dbt test` en verde | Watermark movido a `ingested_at_utc` + **test singular de reconciliación** `assert_no_events_lost_bronze_to_silver` que falla si algún `event_id` de bronze no está en silver |
| **`compaction.py` roto** | Los `CALL` de Iceberg no aceptan expresiones SQL (`TIMESTAMPADD`), solo literales | Corte calculado en Python y pasado como literal `TIMESTAMP '...'`; verificado contra el stack real |
| **El problema de negocio seguía sin resolverse** | El pipeline copiaba al lakehouse pero nada borraba de SQL Server: las tablas crecían igual | `AuditRetentionWorker` + ADR-0006, con las tres invariantes de seguridad |

El patrón de los tres: **el sistema "funcionaba" y los tests pasaban**. Lo que los encontró no fue el happy path, sino preguntarse qué pasa con un evento tardío, qué pasa la primera vez que corre un job que nadie ejecutó, y si el problema del enunciado quedó realmente resuelto.

---

# Evaluación y defendibilidad de decisiones

## 1. Impacto relacional vs. analytics

Un log de auditoría es **append-only y de lectura analítica** (rangos de fecha, agregados), mientras SQL Server está optimizado como **row-store OLTP** (B-trees clusterizados, page splits, log de transacciones). Mezclar ambos patrones en la misma instancia produce contención real: cada INSERT de auditoría compite por buffer pool y log flush con la transacción de negocio que lo originó, y los índices que evitan el table scan en consultas de cumplimiento crecen sin límite junto a un dato que, por regulación, casi nunca se borra.

| | SQL Server (Enterprise, licencia por core) | S3 + Iceberg |
|---|---|---|
| Almacenamiento | Storage premium del motor, con IOPS que la auditoría fría no necesita | ~US$0.023/GB-mes (S3 Standard), independiente del cómputo |
| Cómputo | Acoplado al storage: no se puede pagar solo por GB frío | Desacoplado: el storage crece solo; el cómputo se paga por consulta/job |
| Consulta de rango de 90 días | Escaneo de índice sobre una tabla que compite con el OLTP | Partition pruning + columnar: se lee solo lo necesario |
| Licencia | Por core del servidor completo, aunque la mayor parte del volumen sea auditoría fría | No aplica (object storage + motores open source) |

**La métrica costo-beneficio** es el **costo por GB-mes retenido, separado del costo por consulta**. En SQL Server ambos están acoplados y escalan con cores licenciados; en el Lakehouse el almacenamiento escala con GB (centavos) y el cómputo solo se paga cuando alguien consulta. El beneficio adicional, menos visible pero más valioso: al retirar el dato frío, el *working set* del OLTP se reduce y el motor relacional vuelve a rendir para lo que se licenció.

La conclusión no es "SQL Server es malo": es que **pagar el perfil de costo de un motor OLTP por un dato que se comporta como analítico es el anti-patrón**.

## 2. Criterio de herramientas

**PySpark** es dueño de lo que requiere control imperativo del motor: leer una fuente semi-estructurada, resolver duplicados por reintento (`MERGE INTO` por `event_id`), particionar, y las operaciones de mantenimiento de archivos (`rewrite_data_files`, `expire_snapshots`) que ninguna herramienta declarativa expone bien.

**dbt** es dueño de lo que es legítimamente SQL y se beneficia de ser declarativo, testeable y documentado junto al código: tipado de negocio, deduplicación defensiva, agregados de cumplimiento, y — tan importante como el SQL — los tests (`not_null`, `unique`, **reconciliación entre capas**) y el linaje que un auditor puede revisar sin leer Python.

**Glue/Catalog** no cambia esa división: lo que aporta es que **el modelo de tablas y el SQL no saben qué catálogo hay detrás**. Como el catálogo de Iceberg es una interfaz pluggable (REST / Hive Metastore / Glue / Nessie), la gobernanza de producción (Lake Formation, permisos a nivel de columna sobre campos sensibles, un catálogo único compartido entre Spark/Athena/QuickSight) se obtiene configurando Glue como implementación de esa interfaz — sin reescribir modelos dbt ni jobs PySpark. Esta PoC lo demuestra en la práctica: ya se cambió de object storage (MinIO → LocalStack) sin tocar modelos ni jobs.

## 3. Resiliencia & consistencia

Si `OutboxWorker` cae durante un pico, los eventos ya commiteados **no se pierden**: siguen en `Outbox` como `Pending` o `Processing` con un lease. Al reiniciar, cualquier instancia reclama con `WHERE Status = 0 OR (Status = 1 AND LeaseExpiresAtUtc < @now)` — exactamente las filas que quedaron a medias. El replay es "volver a correr el mismo polling sobre el mismo estado persistido".

La entrega es **at-least-once** (un evento puede llegar dos veces si el worker cae tras escribir en S3 pero antes de marcar `Processed`). Lo que lo convierte en **cero pérdida y cero duplicación en el resultado final** es que cada escritura corriente abajo es idempotente por `event_id`: el objeto en S3 se sobrescribe con la misma clave, y el `MERGE INTO` de Iceberg no inserta dos veces la misma llave. **At-least-once en la entrega + merge idempotente en destino = effectively-once en el dato final**, sin exigir exactly-once en ningún punto intermedio.

Y la purga no rompe esa garantía: solo borra de SQL Server lo que `Outbox.Status = Processed` confirma que ya está en el lakehouse.

Esto se **demuestra, no se argumenta**: `chaos-replay` mata el worker a mitad de un lote y verifica que los eventos que sembró estén completos en ambos lados, con la consulta de duplicados vacía. Última ejecución: **15 == 15, cero duplicados**.

La aserción va sobre el cohorte que siembra la propia corrida (`CHAOS-TEST-<run>-%`, con un identificador por ejecución) y no sobre el total de las tablas, precisamente porque con la purga de retención activa SQL Server conserva solo la ventana caliente mientras Iceberg guarda el histórico completo — comparar totales daría un falso negativo. El identificador por corrida se agregó tras otro falso negativo real: SQL Server conserva su volumen entre reinicios del stack, así que un filtro `CHAOS-TEST-%` contaba también los eventos de corridas anteriores (36 vs. 15). Es un detalle pequeño que ilustra algo más general: **al agregar una capacidad nueva hay que revisar qué verificaciones existentes invalida.**

## 4. Control del output de IA

Detalle con prompts en `docs/ia-usage.md`. El caso más ilustrativo de la fase de diseño: la IA propuso **CDC nativo de SQL Server** como la solución de offloading — respuesta genéricamente correcta que no validó dos restricciones reales: (a) CDC exige SQL Server Agent, una dependencia operativa extra en una PoC que debe ser minimalista y dockerizada; (b) ataría el contrato de datos del lakehouse al formato interno de change-tracking de SQL Server en vez de a un contrato de dominio versionable. Se descartó en favor del Outbox Pattern (ADR-0001).

El caso más ilustrativo de la fase de ejecución: la IA propuso la imagen `mcr.microsoft.com/mssql-tools18`, **que no existe** — una alucinación perfectamente plausible (sigue la convención real de Microsoft Container Registry y existe como nombre de *paquete*, no de imagen). Lo delató el primer `docker compose up` real, no una revisión de código: `sqlcmd` ya viene dentro de la propia imagen `mssql/server`. De ahí la regla que gobernó el resto del trabajo: **ninguna imagen, jar o endpoint se da por existente hasta que un contenedor real lo demuestra** — la misma disciplina que después destapó el retiro de MinIO del registro público, el conector `hadoop-aws` ausente y el Thrift Server roto.

**Pero el control más importante no fue corregir respuestas, fue pedir la revisión adversarial.** Con el stack corriendo end-to-end y los tests en verde, un prompt explícito de "revisá esto como lo revisaría un senior" destapó una **pérdida silenciosa de datos** (el watermark sobre tiempo de negocio en vez de tiempo de llegada) y el hecho de que **el problema de negocio seguía sin resolverse** (nada purgaba SQL Server). Ninguna de las dos era visible en el código ni en los tests: la IA las había generado, y la IA las encontró — pero solo porque se le pidió buscarlas. Esa es la diferencia entre usar IA para producir y **orquestarla**: el aporte humano fue decidir qué verificar y diseñar el caso que rompería la garantía, no escribir el SQL. Las cinco reglas de verificación que quedaron de ahí están al final de `docs/ia-usage.md`.
