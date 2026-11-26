"""
Job de ingesta bronze: landing zone (JSON escrito por TransactionalCore.
OutboxWorker) -> tabla Iceberg bronze.audit_logs.

Responsabilidad exacta de este job (ver README, pregunta 03.2): todo lo
operativo e imperativo — leer una fuente semi-estructurada, tipar el
esquema, resolver duplicados por reintento del Outbox (idempotencia) y
escribir con particionamiento correcto. Lo declarativo/analítico vive en
dbt, no acá.

Particionamiento: oculto por día de `occurred_at_utc` (ver
docs/adr/0004-particionamiento-compactacion.md) — se evita una columna
física derivada y se evita combinar con tenant/entidad para no generar el
small-files problem en un volumen diario moderado de eventos de auditoría.

Idempotencia: MERGE INTO por `event_id`. El OutboxWorker (.NET) entrega el
evento "al menos una vez" (at-least-once); este MERGE es lo que convierte
esa garantía en "efectivamente una vez" (effectively-once) en el resultado
final de la tabla.

Lectura de la landing zone vía boto3, no vía `spark.read.json("s3a://...")`:
la imagen `tabulario/spark-iceberg` no trae el conector genérico de Hadoop
(`hadoop-aws` / `S3AFileSystem`) que esa ruta necesita -- solo trae el
`S3FileIO` propio de Iceberg, que sí usamos (indirectamente, vía el catálogo
REST) para leer/escribir la tabla `bronze.audit_logs`. Agregar el conector
de Hadoop implicaría bajar jars adicionales vía Maven en cada arranque del
contenedor, la misma fragilidad de red que ya se decidió evitar (ver
spark_session.py). boto3 lee los objetos crudos sin necesitar ese conector.
"""
import json
import os
import sys

import boto3
from pyspark.sql.functions import col, current_timestamp, to_timestamp
from pyspark.sql.types import IntegerType, StringType, StructField, StructType

from spark_session import CATALOG_NAME, build_spark_session

TABLE_NAME = f"{CATALOG_NAME}.bronze.audit_logs"

EVENT_SCHEMA = StructType(
    [
        StructField("event_id", StringType(), nullable=False),
        StructField("entity_type", StringType(), nullable=False),
        StructField("entity_id", StringType(), nullable=False),
        StructField("action", StringType(), nullable=False),
        StructField("detail", StringType(), nullable=True),
        StructField("occurred_at_utc", StringType(), nullable=False),
        StructField("schema_version", IntegerType(), nullable=True),
    ]
)


def _s3_client():
    return boto3.client(
        "s3",
        endpoint_url=os.environ.get("S3_ENDPOINT", "http://localstack:4566"),
        aws_access_key_id=os.environ.get("S3_ACCESS_KEY", "test"),
        aws_secret_access_key=os.environ.get("S3_SECRET_KEY", "test"),
        region_name=os.environ.get("AWS_REGION", "us-east-1"),
    )


def read_landing_events(bucket: str, prefix: str) -> list[dict]:
    client = _s3_client()
    paginator = client.get_paginator("list_objects_v2")

    events = []
    for page in paginator.paginate(Bucket=bucket, Prefix=prefix):
        for obj in page.get("Contents", []):
            body = client.get_object(Bucket=bucket, Key=obj["Key"])["Body"].read()
            events.append(json.loads(body))

    return events


def ensure_table_exists(spark) -> None:
    spark.sql(
        f"""
        CREATE TABLE IF NOT EXISTS {TABLE_NAME} (
            event_id        STRING,
            entity_type     STRING,
            entity_id       STRING,
            action          STRING,
            detail          STRING,
            occurred_at_utc TIMESTAMP,
            schema_version  INT,
            ingested_at_utc TIMESTAMP
        )
        USING iceberg
        PARTITIONED BY (days(occurred_at_utc))
        """
    )


def ingest(bucket: str, prefix: str) -> int:
    spark = build_spark_session("bronze-audit-logs-ingest")
    ensure_table_exists(spark)

    events = read_landing_events(bucket, prefix)
    print(f"Leídos {len(events)} eventos de s3://{bucket}/{prefix}")

    raw = (
        spark.createDataFrame(events, schema=EVENT_SCHEMA)
        .withColumn("occurred_at_utc", to_timestamp(col("occurred_at_utc")))
        .withColumn("ingested_at_utc", current_timestamp())
    )

    raw.createOrReplaceTempView("incoming_events")

    # MERGE por event_id: si el OutboxWorker reintentó un evento ante un
    # crash a mitad de lote, el mismo event_id llega más de una vez a la
    # landing zone, pero nunca se duplica en bronze.
    spark.sql(
        f"""
        MERGE INTO {TABLE_NAME} t
        USING incoming_events s
        ON t.event_id = s.event_id
        WHEN NOT MATCHED THEN INSERT *
        """
    )

    count = spark.sql(f"SELECT count(*) FROM {TABLE_NAME}").first()[0]
    print(f"bronze.audit_logs ahora tiene {count} filas (post-merge).")
    return count


if __name__ == "__main__":
    bucket = sys.argv[1] if len(sys.argv) > 1 else "raw-landing"
    prefix = sys.argv[2] if len(sys.argv) > 2 else "audit-events/"
    ingest(bucket, prefix)
