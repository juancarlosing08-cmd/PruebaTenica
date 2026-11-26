-- Capa de staging: solo renombrado/tipado ligero sobre bronze, sin lógica de
-- negocio. Es la frontera explícita entre "lo que escribió PySpark" y "lo
-- que dbt empieza a gobernar" (ver README, pregunta 03.2).
select
    event_id,
    entity_type,
    entity_id,
    action,
    detail,
    cast(occurred_at_utc as timestamp) as occurred_at_utc,
    -- Momento en que el evento ATERRIZÓ en el lakehouse, distinto de
    -- occurred_at_utc (cuándo ocurrió en el negocio). Se arrastra hasta
    -- silver porque es la única marca monótona respecto al orden de
    -- llegada, y por lo tanto la única válida como watermark incremental
    -- (ver silver_audit_logs.sql).
    cast(ingested_at_utc as timestamp) as ingested_at_utc,
    schema_version
from {{ source('bronze', 'audit_logs') }}
