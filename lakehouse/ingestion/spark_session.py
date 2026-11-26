"""
Construcción centralizada de la SparkSession con el catálogo Iceberg.

SRP: ningún job (bronze_ingest.py, compaction.py) repite la configuración de
catálogo/S3 — todos importan `build_spark_session()`. Cambiar de catálogo
REST local a AWS Glue en producción es editar este único archivo (o, más
realista en despliegue, solo las variables de entorno que lee), sin tocar
la lógica de los jobs. Ver docs/adr/0002-catalogo-iceberg-local-vs-glue.md.
"""
import os

from pyspark.sql import SparkSession

CATALOG_NAME = "lakehouse"


def build_spark_session(app_name: str) -> SparkSession:
    warehouse_path = os.environ.get("ICEBERG_WAREHOUSE", "s3a://lakehouse-warehouse/")
    catalog_uri = os.environ.get("ICEBERG_CATALOG_URI", "http://iceberg-rest:8181")
    # LocalStack como stand-in de S3 (ver docs/adr/0005-minio-retirado-localstack.md).
    s3_endpoint = os.environ.get("S3_ENDPOINT", "http://localstack:4566")
    s3_access_key = os.environ.get("S3_ACCESS_KEY", "test")
    s3_secret_key = os.environ.get("S3_SECRET_KEY", "test")

    # No se declara spark.jars.packages: la imagen `tabulario/spark-iceberg`
    # usada en docker-compose ya trae empaquetados los jars de
    # iceberg-spark-runtime y iceberg-aws-bundle. Resolverlos vía Maven en
    # cada arranque del contenedor sería una dependencia de red innecesaria
    # para una PoC que debe poder correr sin salida a internet una vez
    # descargadas las imágenes.
    builder = (
        SparkSession.builder.appName(app_name)
        .config("spark.sql.extensions", "org.apache.iceberg.spark.extensions.IcebergSparkSessionExtensions")
        .config(f"spark.sql.catalog.{CATALOG_NAME}", "org.apache.iceberg.spark.SparkCatalog")
        .config(f"spark.sql.catalog.{CATALOG_NAME}.catalog-impl", "org.apache.iceberg.rest.RESTCatalog")
        .config(f"spark.sql.catalog.{CATALOG_NAME}.uri", catalog_uri)
        .config(f"spark.sql.catalog.{CATALOG_NAME}.warehouse", warehouse_path)
        .config(f"spark.sql.catalog.{CATALOG_NAME}.io-impl", "org.apache.iceberg.aws.s3.S3FileIO")
        .config(f"spark.sql.catalog.{CATALOG_NAME}.s3.endpoint", s3_endpoint)
        .config(f"spark.sql.catalog.{CATALOG_NAME}.s3.access-key-id", s3_access_key)
        .config(f"spark.sql.catalog.{CATALOG_NAME}.s3.secret-access-key", s3_secret_key)
        .config(f"spark.sql.catalog.{CATALOG_NAME}.s3.path-style-access", "true")
        .config("spark.sql.defaultCatalog", CATALOG_NAME)
    )

    return builder.getOrCreate()
