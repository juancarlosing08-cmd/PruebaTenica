-- Test de reconciliación entre capas: ningún event_id que exista en bronze
-- puede faltar en silver. Devuelve filas => el test falla.
--
-- Por qué existe: los tests de columna (not_null, unique) validan la FORMA
-- del dato, no su COMPLETITUD entre capas. Un bug en la cláusula incremental
-- de silver puede descartar eventos silenciosamente y aun así dejar todos los
-- not_null/unique en verde -- exactamente lo que pasó con un watermark sobre
-- occurred_at_utc en vez de ingested_at_utc (bronze=24 / silver=23, con
-- `dbt run` y `dbt test` reportando éxito).
--
-- Este es el test que convierte el claim "cero pérdida" del README en algo
-- verificable automáticamente, no en una afirmación de confianza.
select
    b.event_id,
    b.occurred_at_utc,
    b.ingested_at_utc
from {{ source('bronze', 'audit_logs') }} as b
left join {{ ref('silver_audit_logs') }} as s
    on s.event_id = b.event_id
where s.event_id is null
