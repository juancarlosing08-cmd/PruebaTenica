-- Silver: tipado de negocio + reglas de validación declaradas en SQL +
-- defensa en profundidad de idempotencia. bronze_ingest.py ya deduplica por
-- event_id vía MERGE INTO; este `row_number` adicional es intencional, no
-- redundancia accidental: cubre el caso de que silver se re-materialice
-- sobre una ventana de bronze que todavía reciba un MERGE concurrente.
{{ config(
    materialized='incremental',
    incremental_strategy='merge',
    unique_key='event_id'
) }}

with ranked as (
    select
        *,
        row_number() over (partition by event_id order by ingested_at_utc desc) as rn
    from {{ ref('stg_audit_logs') }}
    {% if is_incremental() %}
        -- El watermark va sobre `ingested_at_utc` (cuándo llegó al lakehouse),
        -- NUNCA sobre `occurred_at_utc` (cuándo ocurrió en el negocio).
        --
        -- Por qué: el Outbox entrega at-least-once y sin orden garantizado, así
        -- que un evento reprocesado tras una caída del worker llega DESPUÉS pero
        -- con fecha de negocio ANTERIOR a lo ya materializado. Con un watermark
        -- sobre occurred_at_utc ese evento queda excluido para siempre --
        -- pérdida silenciosa de datos, en el mismo escenario de replay que esta
        -- arquitectura promete resolver. Se detectó ejecutando el caso real
        -- (bronze=24 / silver=23) y se previene con el test singular
        -- tests/assert_no_events_lost_bronze_to_silver.sql.
        where ingested_at_utc > (
            select coalesce(max(ingested_at_utc), cast('1970-01-01' as timestamp))
            from {{ this }}
        )
    {% endif %}
)

select
    event_id,
    entity_type,
    entity_id,
    action,
    detail,
    occurred_at_utc,
    ingested_at_utc,
    coalesce(schema_version, 1) as schema_version
from ranked
where rn = 1
