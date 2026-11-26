-- Gold: agregado de cumplimiento listo para consumo por BI/auditoría
-- regulatoria ("¿cuántos eventos de qué tipo ocurrieron por día?"), sin que
-- el consumidor final necesite conocer la tabla cruda ni su particionamiento.
{{ config(materialized='table') }}

select
    cast(occurred_at_utc as date) as event_date,
    entity_type,
    action,
    count(*) as event_count
from {{ ref('silver_audit_logs') }}
group by 1, 2, 3
