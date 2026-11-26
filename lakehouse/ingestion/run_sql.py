"""
Utilidad de inspección manual: corre una consulta SQL contra el catálogo
"lakehouse" (el que configura spark_session.py, apuntando a nuestro
iceberg-rest + localstack reales).

No usar el CLI `spark-sql` suelto para esto: esa herramienta arranca con el
catálogo "demo" que trae pre-horneado en spark-defaults.conf la imagen base
`tabulario/spark-iceberg`, apuntando a los servicios de SU propio
docker-compose de referencia ("rest", "minio") -- que no existen en esta red
y por eso la consulta falla con un RESTException de conexión. Ver
docs/guia-ejecucion-local.md.

Uso:
    python3 run_sql.py "SELECT * FROM lakehouse.bronze.audit_logs"
"""
import sys

from spark_session import build_spark_session

if __name__ == "__main__":
    query = sys.argv[1]
    spark = build_spark_session("ad-hoc-query")
    spark.sql(query).show(n=200, truncate=False)
