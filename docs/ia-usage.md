# Log de uso orquestado de IA

> Este documento es un entregable, no un apéndice. El eje "Criterio y uso de IA" pesa 30% de la rúbrica, y la forma de demostrarlo no es una afirmación genérica ("usé Claude para ayudarme") sino una bitácora verificable de **qué se le pidió, qué respondió, qué estaba mal o era genérico, y qué decisión senior lo corrigió**.
>
> Se usó Claude (Claude Code, Opus 5) como asistente principal de arquitectura durante el diseño de esta prueba, en una sesión de planeación explícita antes de escribir una sola línea de código y para escribir el codigo se alterno entre Sonnet y Opus (ver `/docs/adr` para el detalle de cada decisión referenciada aquí).

## La conclusión primero: la IA falla de formas distintas, y cada una se detecta distinto

Lo que más valor dio en esta prueba no fue "pedirle código a la IA", sino **clasificar cómo se equivoca** y aplicarle a cada modo de falla una verificación diferente. Esa es la tabla que resume toda la bitácora:

| Modo de falla | Ejemplo real en esta prueba | Qué lo detecta | Peligrosidad |
|---|---|---|---|
| **Respuesta genérica "de manual"** | Propuso CDC porque es la respuesta más citada, sin validar las restricciones del enunciado | Leer el enunciado con la respuesta al lado | Media — se ve razonando |
| **Alucinación** | Propuso la imagen `mcr.microsoft.com/mssql-tools18`, que **no existe** | El primer `docker compose up` real | Baja — explota de inmediato |
| **Supuesto no verificado del entorno** | Asumió que la imagen de Spark traía el conector `hadoop-aws`; que el CLI `spark-sql` usaría nuestro catálogo | Ejecutar el job, no leerlo | Media — explota tarde |
| **Conocimiento obsoleto** | MinIO y LocalStack `latest` como opciones gratuitas: ambas dejaron de serlo en 2025-2026 | `docker pull` real + búsqueda de la causa | Media |
| **Error de lógica que pasa los tests** | Watermark incremental sobre `occurred_at_utc`: descartaba eventos tardíos en silencio | Diseñar un caso adversarial a propósito | **Alta** — se entrega en verde |
| **Omisión silenciosa de un requisito** | Construyó el offloading completo y **nunca purgó SQL Server**: el problema de negocio seguía intacto | Releer el enunciado contra el entregable terminado | **Alta** — no hay nada "mal" en pantalla |

Las dos últimas son las que importan: **ninguna se detecta revisando código ni mirando tests verdes.** Las encontró un prompt explícito de revisión adversarial (fase 3).

---

## Fase 1 — Diseño (antes de escribir código)

### 1. CDC propuesto como "la" solución de offloading

**Prompt:** *"¿Cómo desacoplo el log de auditoría de SQL Server sin bloquear la transacción de negocio?"*

**Respuesta de la IA:** CDC (Change Data Capture) nativo de SQL Server, como la opción "de facto" — es la más citada en la literatura de integración de datos.

**Problema:** CDC depende de que **SQL Server Agent** esté corriendo y configurado; en una imagen de contenedor Linux minimalista eso es fricción operativa real. Peor: expone el *formato interno* de change-tracking (tablas `cdc.*`, metadata de LSN) como contrato hacia el pipeline, acoplando el lakehouse a un detalle de implementación del motor relacional en vez de a un contrato de evento versionado por la aplicación.

**Corrección:** Outbox Pattern — el evento se escribe explícitamente dentro de la misma transacción EF Core que el negocio y el audit log. El contrato lo define la aplicación, es trivial de versionar, y no depende de ningún servicio extra de SQL Server. → `docs/adr/0001-outbox-vs-cdc.md`

### 2. `dbt-glue` propuesto para una PoC que debe correr offline

**Prompt:** *"Diseña el pipeline de transformación con dbt sobre Iceberg usando Glue, dockerizado localmente"*

**Respuesta de la IA:** usar el adapter `dbt-glue` para correr dbt contra AWS Glue.

**Problema:** `dbt-glue` no es un adapter offline — lanza **Glue Interactive Sessions** reales, con credenciales y conectividad a AWS. Es inviable por definición en un `docker-compose` 100% local. La IA tomó la palabra "Glue" del enunciado literalmente y no la cruzó con el requisito "dockerizado localmente" del mismo enunciado.

**Corrección:** `dbt-spark` dentro del contenedor Spark, y — más importante — identificar que la pieza que en AWS se reemplaza por Glue es el **catálogo**, no el motor: migrar es cambiar `catalog-impl`/`uri`, sin tocar un modelo dbt. → `docs/adr/0002`, `docs/adr/0003`

### 3. Particionamiento que habría *causado* el problema que se pedía evitar

**Prompt:** *"Propón el particionamiento para la tabla de auditoría en Iceberg"*

**Respuesta de la IA:** particionar por `tenant_id` + `event_date` (columnas físicas derivadas), para favorecer el pruning por cliente.

**Problema:** con alta cardinalidad de `tenant_id` cruzada con partición diaria, el volumen real por tenant/día es bajo → **muchísimas particiones minúsculas**, que es exactamente el *small files problem* que la prueba pide prevenir. Técnicamente defendible en abstracto, ineficiente para el patrón de acceso real (consultas de cumplimiento por ventana de tiempo, no por tenant aislado).

**Corrección:** partición oculta por `days(occurred_at_utc)` únicamente; la selectividad fina se resuelve con las estadísticas min/max por archivo de Iceberg, más compactación programada. → `docs/adr/0004`

---

## Fase 2 — Ejecución (lo que solo un contenedor corriendo pudo desmentir)

Esta fase no existía en el plan original: apareció porque se decidió **no entregar nada que no se hubiera ejecutado al menos una vez**. Las seis fricciones con su síntoma exacto están en `docs/guia-ejecucion-local.md` §6; acá van las tres más ilustrativas del punto de vista del uso de IA.

### 4. Alucinación pura: una imagen de Docker que no existe

**Respuesta de la IA:** el servicio de inicialización de base de datos debía usar `mcr.microsoft.com/mssql-tools18:latest`.

**Síntoma real:** `failed to resolve reference ... mssql-tools18:latest: not found` en el primer `docker compose up`.

**Por qué es interesante:** es una alucinación *perfectamente plausible* — ese nombre sigue la convención real de Microsoft Container Registry y existe como nombre de paquete (`mssql-tools18`), solo que no como imagen. Ninguna revisión de código la habría detectado; solo un `docker pull`.

**Corrección:** `sqlcmd` ya viene empaquetado dentro de la propia imagen `mcr.microsoft.com/mssql/server`, en `/opt/mssql-tools18/bin/`. Se reusa esa imagen para el job de init. **De acá salió la regla que gobernó el resto del trabajo: ninguna imagen, jar o endpoint se da por existente hasta que un contenedor real lo demuestre.**

### 5. Supuestos no verificados sobre lo que la imagen trae

**Prompt (literal, pegando el error):** *"ok ya funciono ya avance pero ahora estoy teniendo el siguiente error"* + el stack trace de `java.lang.ClassNotFoundException: Class org.apache.hadoop.fs.s3a.S3AFileSystem not found`.

**Respuesta previa de la IA:** había escrito la ingesta como `spark.read.json("s3a://raw-landing/...")`, asumiendo que la imagen `tabulario/spark-iceberg` traía el conector genérico de Hadoop para S3.

**Problema:** la imagen trae el `S3FileIO` **propio de Iceberg** (para la tabla), no el conector `hadoop-aws` (para rutas `s3a://` genéricas). Son dos cosas distintas que se confunden fácil. La salida "obvia" era agregar los jars vía `spark.jars.packages`, pero eso introduce una descarga desde Maven en **cada** arranque del contenedor: una dependencia de red frágil justo en el camino crítico de la PoC.

**Corrección:** leer la landing zone con `boto3` (SDK de AWS para Python) y pasarle los datos ya en memoria a Spark. Elimina la dependencia del conector y del jar. El mismo patrón se repitió con el CLI `spark-sql`, que usa el catálogo `demo` pre-horneado por la imagen apuntando a hosts inexistentes en nuestra red → se resolvió con `run_sql.py` y un `spark-defaults.conf` propio.

### 6. Conocimiento obsoleto: dos productos que dejaron de ser gratuitos

**Respuesta de la IA:** MinIO como object storage S3-compatible local (el estándar de facto durante años).

**Síntoma real:** `pull access denied for minio/minio`. Investigando: MinIO retiró su namespace del registro público en 2025; incluso Quay.io responde 401 anónimo. Al migrar a LocalStack, su `latest` murió con exit code 55 pidiendo `LOCALSTACK_AUTH_TOKEN` — también dejó de ser gratuito bajo esa etiqueta.

**Corrección:** LocalStack **fijado en `3.8.1`** (última versión community sin token verificada funcionando), elegido sobre Garage por fidelidad de la API de S3 frente a AWSSDK.S3 y S3FileIO. → `docs/adr/0005-minio-retirado-localstack.md`

**Lo valioso no fue el reemplazo, fue lo que demostró:** cambiar el object storage no requirió tocar **una sola línea** del worker .NET ni de los jobs PySpark — solo configuración. El `IRawLandingWriter` (DIP) se validó solo, en un escenario que nadie planeó.

---

## Fase 3 — Revisión adversarial: el prompt que más valor generó

**Prompt (literal):** *"quiero que realices una revisión detallada de todo lo que se construyó, si las decisiones que se tomaron fueron las acertadas para la prueba, y también si solo con el README tenemos para que el revisor ejecute y pueda calificar todo"*

En ese momento el stack corría end-to-end, `dbt test` daba 7/7 en verde y el README estaba escrito. Todo "funcionaba". Ese prompt encontró tres cosas:

### 6.1 Pérdida silenciosa de datos (el hallazgo más grave de toda la prueba)

La IA había escrito el filtro incremental de `silver` como `where occurred_at_utc > max(occurred_at_utc)`. Parece correcto y es el patrón más común en tutoriales de dbt. Pero `occurred_at_utc` es **tiempo de negocio**, y el Outbox entrega *at-least-once y sin orden garantizado*: un evento reprocesado tras una caída del worker llega después pero con fecha anterior → **queda excluido para siempre**.

No se argumentó: se probó. Se insertó un evento con fecha de ayer y se midió:

```
ANTES:    bronze=23  silver=23
DESPUÉS:  bronze=24  silver=23      ← un evento desaparecido
¿Dónde?   bronze: 1    silver: 0
dbt run: "Completed successfully"    dbt test: 7/7 PASS
```

El bug ocurría **exactamente en el escenario de replay que esta arquitectura promete resolver**, y pasaba todos los tests. Corrección: watermark sobre `ingested_at_utc` (tiempo de llegada, sí monótono) **más un test singular de reconciliación** (`assert_no_events_lost_bronze_to_silver`) que falla si algún `event_id` de bronze no está en silver — para que este tipo de bug no pueda volver a pasar en silencio. Verificado con dos eventos tardíos: `25 / 25`.

### 6.2 El problema de negocio seguía sin resolverse

La IA construyó impecablemente los cuatro ejes tal como estaban enumerados… y **nunca purgó SQL Server**. El pipeline copiaba la auditoría al lakehouse, pero las tablas relacionales seguían creciendo igual: el problema que origina el enunciado (*"crecen desmedidamente, degradando el rendimiento relacional y elevando los costos"*) quedaba intacto. El README incluso se titulaba "Retención".

Es el modo de falla más peligroso porque **no hay nada incorrecto en pantalla**: hay que releer el enunciado contra el entregable terminado y preguntarse "¿esto resuelve el problema, o solo los entregables?". Corrección: `AuditRetentionWorker` con tres invariantes de seguridad → `docs/adr/0006-retencion-y-purga-sql-server.md`.

### 6.3 Un job que nadie había ejecutado estaba roto

`compaction.py` nunca se había corrido. La primera ejecución real falló: los procedimientos `CALL` de Iceberg aceptan literales, no expresiones SQL, y la IA había escrito `older_than => TIMESTAMPADD(HOUR, -2160, current_timestamp())`. Corrección: calcular el corte en Python y pasarlo como literal `TIMESTAMP '...'`.

**La lección operativa:** "el código existe y parece correcto" ≠ "el código corre". De los tres hallazgos, dos venían de piezas que el happy path nunca tocaba.

---

## Las reglas de verificación que quedaron

Destiladas de los fallos de arriba, y aplicadas al resto del trabajo:

1. **Nada existe hasta que un contenedor lo demuestra.** Ninguna imagen, jar, endpoint o CLI se asume disponible (regla nacida del caso #4).
2. **Todo job se ejecuta al menos una vez antes de entregarse**, incluso los que "obviamente" funcionan (caso #6.3).
3. **Cada afirmación del README debe mapear a un comando que la demuestre.** De ahí salieron `chaos-replay` (cero pérdida/duplicados), la demo de retención (el dato sale de SQL Server y sigue en Iceberg) y el test de reconciliación.
4. **Para cada garantía, diseñar el caso adversarial que la rompería** — no verificar el happy path (caso #6.1).
5. **Al terminar, releer el enunciado contra el entregable** y preguntar si resuelve el *problema*, no solo los *entregables* (caso #6.2).

## Transparencia adicional

- **Boilerplate repetitivo** (DTOs, `DbContext`, DI, `docker-compose.yml`, Dockerfiles): generado con asistencia de IA y revisado línea por línea. Nada se aceptó sin compilar o validar sintácticamente.
- **El formato de la documentación fue decisión humana, no sugerencia de la IA:** usar ADRs con tabla de alternativas descartadas, mantener esta bitácora, y documentar las fricciones de ejecución en vez de ocultarlas. La IA ejecutó el formato una vez decidido.
- **Dónde la IA aportó más:** velocidad en lo mecánico (scaffolding, boilerplate, sintaxis de Iceberg/dbt que no se memoriza) y, sobre todo, **capacidad de ejecutar verificaciones rápido** — insertar un evento tardío, medir, confirmar el bug y validar el fix tomó minutos.
- **Dónde el criterio humano fue indispensable:** elegir qué restricción del enunciado pesa más cuando dos se contradicen, decidir qué simplificar en una PoC y qué no, y — lo más importante — **pedir explícitamente la revisión adversarial**. Sin el prompt de la fase 3, esta prueba se entregaba con una pérdida silenciosa de datos y sin resolver el problema de negocio, con todos los tests en verde.
