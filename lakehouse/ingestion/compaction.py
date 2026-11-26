"""
Job de mantenimiento de la tabla bronze.audit_logs: corrige el small-files
problem generado por la ingesta frecuente en micro-lotes y controla el
crecimiento de metadata de snapshots.

Se corre periódicamente (fuera de este repo, vía el orquestador que
corresponda — en la PoC, manualmente o desde scripts/demo.ps1) y NO en cada
ciclo de ingesta: compactar en cada micro-lote anularía el propósito de
bin-packing (estarías reescribiendo archivos que todavía no terminaron de
acumularse).

Ver docs/adr/0004-particionamiento-compactacion.md para la justificación
completa de tamaño objetivo y ventana de retención de snapshots.
"""
from datetime import datetime, timedelta, timezone

from spark_session import CATALOG_NAME, build_spark_session

from bronze_ingest import TABLE_NAME

# Nombre de tabla relativo al catálogo: los procedimientos CALL de Iceberg
# reciben la tabla como 'namespace.tabla', sin el prefijo del catálogo.
TABLE_IN_CATALOG = TABLE_NAME.removeprefix(f"{CATALOG_NAME}.")

TARGET_FILE_SIZE_BYTES = 256 * 1024 * 1024  # ~256MB, punto medio del rango 128-512MB recomendado por Iceberg
SNAPSHOT_RETENTION_DAYS = 90  # ventana mínima de trazabilidad operativa antes de expirar snapshots
MIN_SNAPSHOTS_TO_RETAIN = 10


def compact() -> None:
    spark = build_spark_session("bronze-audit-logs-compaction")

    files_before = spark.sql(f"SELECT count(*) FROM {TABLE_NAME}.files").first()[0]

    spark.sql(
        f"""
        CALL {CATALOG_NAME}.system.rewrite_data_files(
            table => '{TABLE_IN_CATALOG}',
            options => map('target-file-size-bytes', '{TARGET_FILE_SIZE_BYTES}')
        )
        """
    )

    # El timestamp se calcula en Python y se pasa como literal: los
    # procedimientos CALL de Iceberg aceptan literales, no expresiones SQL
    # (un `TIMESTAMPADD(...)` acá falla con "mismatched input '(' expecting
    # STRING") -- verificado ejecutando este job contra el stack real.
    cutoff = datetime.now(timezone.utc) - timedelta(days=SNAPSHOT_RETENTION_DAYS)
    cutoff_literal = cutoff.strftime("%Y-%m-%d %H:%M:%S")

    spark.sql(
        f"""
        CALL {CATALOG_NAME}.system.expire_snapshots(
            table => '{TABLE_IN_CATALOG}',
            older_than => TIMESTAMP '{cutoff_literal}',
            retain_last => {MIN_SNAPSHOTS_TO_RETAIN}
        )
        """
    )

    files_after = spark.sql(f"SELECT count(*) FROM {TABLE_NAME}.files").first()[0]

    print(
        f"Compactación completada para {TABLE_NAME}: "
        f"{files_before} archivos de datos -> {files_after}. "
        f"Snapshots anteriores a {cutoff_literal} UTC expirados "
        f"(reteniendo siempre los últimos {MIN_SNAPSHOTS_TO_RETAIN})."
    )


if __name__ == "__main__":
    compact()
