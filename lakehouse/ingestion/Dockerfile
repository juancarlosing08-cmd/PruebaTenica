# Extiende la imagen de referencia de Apache Iceberg con:
# 1) boto3 -- para leer la landing zone directamente vía la API de S3 (ver
#    bronze_ingest.py). No se usa el conector genérico de Hadoop
#    (hadoop-aws / S3AFileSystem) porque esta imagen no lo trae empaquetado,
#    y bajarlo vía Maven en cada arranque sería una dependencia de red
#    frágil (ver spark_session.py).
# 2) dbt-core + dbt-spark[session] -- dbt corre DENTRO de este mismo
#    contenedor usando el método "session" (SparkSession embebida en el
#    propio proceso de dbt), no contra un Thrift Server externo. Se probó
#    el método "thrift" primero (ADR-0003 original) y el Thrift Server de
#    esta imagen choca con su metastore Derby embebido al abrir una sesión
#    nueva -- un bug de esa combinación imagen/versión, no de este código.
#    Ver docs/adr/0003-motor-dbt-local.md (addendum).
# 3) spark-defaults.conf propio -- registra el catálogo Iceberg "lakehouse"
#    a nivel de archivo (no solo vía spark_session.py en Python), para que
#    CUALQUIER proceso que arranque una SparkSession en este contenedor
#    (dbt incluido) lo vea automáticamente, sin reconfigurarlo.
FROM tabulario/spark-iceberg:latest
RUN pip install --no-cache-dir boto3 "dbt-core==1.8.8" "dbt-spark[session]==1.8.0"
COPY spark-defaults.conf /opt/spark/conf/spark-defaults.conf
