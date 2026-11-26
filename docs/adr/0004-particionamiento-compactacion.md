# ADR-0004: Particionamiento oculto por día + compactación programada para la tabla de auditoría

## Estado
Aceptado.

## Contexto
La tabla `bronze.audit_logs` recibe escrituras frecuentes en micro-lotes (cada ciclo de polling del `OutboxWorker`, potencialmente cada pocos segundos). El patrón de lectura dominante son consultas de cumplimiento del tipo "trazabilidad de los últimos N días" sobre una entidad o rango de tiempo, no búsquedas por un identificador de tenant aislado. Hay que elegir un esquema de particionamiento que favorezca ese patrón de lectura sin generar el *small files problem*.

## Opción descartada: partición por `tenant_id` + `event_date` (columnas físicas derivadas)
Fue la primera sugerencia obtenida de un asistente de IA (ver `docs/ia-usage.md`, entrada #3). Es razonable *en abstracto* (favorece el pruning por cliente), pero combinada con partición diaria y la frecuencia real de ingesta en micro-lotes, produce una combinatoria alta de particiones con pocos eventos cada una — es decir, genera exactamente el problema de archivos pequeños que esta prueba pide prevenir y mitigar, no provocar.

## Decisión
1. **Particionamiento**: partición **oculta** (*hidden partitioning*) de Iceberg por `days(event_timestamp)` únicamente — sin columna física derivada. Iceberg calcula la partición internamente a partir de la columna de timestamp real, por lo que las consultas por rango de fecha hacen *partition pruning* automáticamente sin que el usuario/dbt tenga que filtrar por una columna derivada a mano, y sin pagar el costo de evolución de partición si el criterio de partición cambia a futuro (Iceberg soporta *partition evolution* sin reescribir datos históricos).
2. **Selectividad fina dentro de cada partición** (p. ej. por `entity_type` o `tenant_id`) se resuelve vía estadísticas min/max a nivel de archivo que Iceberg mantiene automáticamente, no vía una partición física adicional.
3. **Compactación programada** (`compaction.py`, job PySpark): ejecuta el procedimiento `rewrite_data_files` con un tamaño objetivo de archivo (~128–512 MB) para consolidar los archivos pequeños producidos por la ingesta en micro-lotes, y `expire_snapshots` para controlar el crecimiento de metadata, respetando una ventana de retención de snapshots alineada al requisito regulatorio de trazabilidad.

## Por qué esto resuelve ACID y evolución de esquema sin trabajo adicional
- **ACID**: cada `rewrite_data_files` y cada `MERGE INTO` de la ingesta son operaciones atómicas a nivel de snapshot de Iceberg — un lector nunca ve un estado intermedio (ni archivos a medio compactar, ni un merge parcial).
- **Evolución de esquema**: nuevas columnas en el payload del evento de auditoría (p. ej. un nuevo campo que agregue un tipo de evento futuro) se agregan de forma aditiva (`ALTER TABLE ... ADD COLUMN` o `mergeSchema` en el escritor), sin reescribir el histórico, porque Iceberg identifica columnas por ID interno y no por posición física en el archivo.

## Consecuencias
- La compactación es un job programado adicional a operar (en producción, un paso de un orquestador tipo Airflow/MWAA; en la PoC, se dispara manualmente vía `scripts/demo.ps1`).
- Elegir partición solo por día asume que el volumen diario de auditoría no es extremo; si creciera órdenes de magnitud, el ADR debería revisarse hacia una partición adicional por hora o por un bucket de baja cardinalidad — se documenta como supuesto explícito, no como limitación oculta.
