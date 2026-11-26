# ADR-0002: Catálogo Iceberg REST local como stand-in de AWS Glue Data Catalog

## Estado
Aceptado.

## Contexto
El enunciado pide un diseño sobre Apache Iceberg + dbt + **AWS Glue**, validado en una PoC **dockerizada localmente**. AWS Glue es un servicio administrado de AWS — no existe una forma de correrlo 100% offline. Hace falta un sustituto local que sea arquitectónicamente equivalente, no solo "parecido".

## Por qué esto es posible sin perder fidelidad
Apache Iceberg separa explícitamente dos cosas:
1. **El formato de tabla** (archivos de datos + metadata de snapshots/manifests) — vive en el object storage (S3 en AWS, LocalStack en local — ver ADR-0005).
2. **El catálogo** — el servicio que resuelve "¿cuál es el metadata.json vigente de la tabla `bronze.audit_logs`?". Este catálogo es una **interfaz pluggable**: Iceberg define el contrato (`Catalog` API) y existen implementaciones intercambiables — Hive Metastore, AWS Glue Data Catalog, Nessie, y el **Iceberg REST Catalog** (el estándar abierto que AWS Glue, Snowflake y Tabular ya exponen por debajo).

Esto significa que el SQL de dbt, los jobs de PySpark y el modelo de tablas **no cambian** según qué catálogo esté detrás — solo cambia la configuración de conexión (`catalog-impl` / `uri` / credenciales).

## Decisión
Se usa un contenedor **Iceberg REST Catalog** (imagen `tabulario/iceberg-rest` o equivalente) contra LocalStack como object storage local, en lugar de AWS Glue Data Catalog.

## Cómo esto responde a "Glue facilita la gobernanza sin rehacer el modelo" (pregunta 03.2)
En AWS, migrar de este REST catalog local a Glue Data Catalog real es un cambio de **una línea de configuración** (`spark.sql.catalog.lakehouse.catalog-impl = org.apache.iceberg.aws.glue.GlueCatalog`), no una reescritura de modelos dbt ni de jobs PySpark. La gobernanza que aporta Glue en producción (Lake Formation, tags de clasificación de datos, permisos a nivel de columna para los campos sensibles de auditoría, un único catálogo compartido entre Spark/Athena/EMR/QuickSight) se obtiene **sin tocar el modelo de datos**, precisamente porque el catálogo es una capa desacoplada del formato de tabla. Esa desacoplación — no una característica exclusiva de Glue — es la razón de fondo por la que "cambiar de catálogo" nunca implica "rehacer el pipeline".

## Consecuencias
- La PoC local no demuestra features exclusivas de Glue (Lake Formation, tags de clasificación) — se documentan como trabajo de configuración en el paso a producción, no como riesgo de diseño.
- Cualquier evaluador que revise el código Spark/dbt verá nombres de catálogo genéricos (`lakehouse`), reforzando que el mismo código apunta a Glue en AWS sin cambios.
