# ADR-0003: dbt-spark como motor local de ejecución para dbt (en vez de dbt-glue o sumar Trino)

## Estado
Aceptado.

## Contexto
dbt necesita un *adapter* que ejecute el SQL compilado contra algún motor de cómputo con acceso a las tablas Iceberg. Las opciones evaluadas:

1. **`dbt-glue`**: adapter oficial de dbt para AWS Glue — ejecuta vía Glue Interactive Sessions.
2. **`dbt-spark`** (método `thrift`): dbt se conecta a un Spark Thrift Server corriendo en el mismo clúster Spark que ya usamos para la ingesta PySpark.
3. **Sumar Trino** (`dbt-trino`) como motor de consulta dedicado sobre Iceberg, con su propio contenedor.

## Decisión
Se usa **`dbt-spark`**, corriendo dentro del **mismo contenedor Spark** que ejecuta `bronze_ingest.py` y `compaction.py`. El método de conexión concreto (`thrift` vs. `session`) se revisó durante la construcción de la PoC — ver addendum abajo.

## Por qué no `dbt-glue`
Ver `docs/ia-usage.md` (entrada #2): fue la primera sugerencia obtenida de un asistente de IA, y es inviable porque Glue Interactive Sessions requiere una cuenta y conectividad real a AWS — no corre offline en `docker-compose`, que es un requisito explícito del enunciado ("dockerizado localmente para su validación de concepto").

## Por qué no sumar Trino
Trino + Iceberg + dbt-trino es una combinación muy común y bien documentada, y hubiera sido una opción igualmente defendible. Se descartó por una razón de **minimalismo explícito del enunciado** ("un entorno minimalista en Docker Compose"): agregar Trino implica un contenedor más, un catálogo de conexión más que mantener sincronizado, y duplicar la lógica de acceso a Iceberg que el contenedor Spark ya tiene que tener para la ingesta. Reusar el mismo Spark para ingesta y para servir a dbt reduce superficie operativa sin perder capacidad real (Spark SQL es un motor de ejecución completo, no una limitación).

## Consecuencias
- El contenedor Spark cumple doble función (jobs batch + runtime de dbt) — en producción esto normalmente se separaría en un clúster de ingesta y un endpoint de consulta (Athena/EMR) independientes; se documenta como simplificación deliberada de la PoC, no como el diseño recomendado a escala.
- Migrar a producción en AWS implica cambiar el `profiles.yml` de dbt de `dbt-spark` a `dbt-glue` o `dbt-athena` — un cambio de configuración de conexión, no de modelos (mismos `models/*.sql`, mismo `schema.yml`), reforzando el punto de ADR-0002 sobre desacoplamiento catálogo/motor/modelo.

## Addendum (misma sesión): método `thrift` descartado en favor de `session`, y limitación del catálogo REST con Views

Al ejecutar esto por primera vez contra Docker real (no solo validar sintaxis), aparecieron dos problemas de la combinación concreta de imágenes elegida — ninguno es un defecto de diseño, pero cambiaron el método de conexión final:

1. **El Spark Thrift Server de la imagen `tabulario/spark-iceberg` choca con su metastore Derby embebido al abrir una sesión nueva** (`Failed to create database 'memory:'... Directory /tmp/derby/memory:/tmp/derby already exists`), haciendo que toda conexión de dbt vía `method: thrift` falle. Es un problema conocido de usar el metastore Hive embebido (no un metastore real) detrás de un Thrift Server de larga duración — no de nuestra configuración de Outbox/Iceberg.
2. En el camino se intentó materializar la capa `staging` como `view` (SQL view real en el catálogo). El catálogo REST que usamos (`tabulario/iceberg-rest`, una implementación de referencia liviana) **no implementa el endpoint opcional de "Views" de la especificación Iceberg REST** (`Server does not support endpoint: POST /v1/{prefix}/namespaces/{namespace}/views`).

**Corrección aplicada:** se cambió `dbt-spark` al **método `session`** — una `SparkSession` embebida directamente en el proceso de dbt, sin Thrift Server ni red de por medio (el mismo mecanismo que ya usan `bronze_ingest.py` y `run_sql.py` con éxito). Esto además permitió **eliminar el contenedor `dbt` separado**: dbt ahora corre vía `docker exec` dentro del contenedor `spark-iceberg` (ver `lakehouse/ingestion/Dockerfile`), una simplificación adicional no planeada originalmente pero consistente con el objetivo de minimalismo de esta PoC. Para que esa `SparkSession` embebida resuelva el catálogo `lakehouse` sin configuración adicional, se agregó `lakehouse/ingestion/spark-defaults.conf` (registra el catálogo a nivel de archivo, no solo vía `spark_session.py` en Python). Para el problema de Views, se cambió la capa `staging` a materialización `ephemeral` (dbt la inlinea como CTE, sin crear ningún objeto en el catálogo) — que además es semánticamente más apropiado para una capa que nadie debe consultar directamente.

En producción (AWS, con Glue Data Catalog real, que sí implementa Views), este segundo punto deja de ser una restricción — se documenta la limitación del catálogo REST liviano usado en la PoC, no una limitación de Iceberg en general.
