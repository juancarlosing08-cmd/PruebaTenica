# ADR-0001: Outbox Pattern como mecanismo de offloading (en vez de CDC o buffer asíncrono genérico)

## Estado
Aceptado.

## Contexto
El core transaccional en .NET 8 + SQL Server necesita emitir eventos de auditoría hacia el pipeline de Big Data sin bloquear la transacción de negocio y sin pérdida de eventos. Las tres opciones evaluadas, tal como las enumera el enunciado, son: Outbox Pattern, Change Data Capture (CDC) nativo de SQL Server, o un buffer asíncrono genérico (p. ej. escribir directo a una cola externa desde el código de aplicación, fuera de la transacción).

## Opciones consideradas

| Criterio | Outbox Pattern | CDC nativo (SQL Server) | Buffer asíncrono "ingenuo" (publish directo a cola, fuera de tx) |
|---|---|---|---|
| Garantía de cero pérdida | Alta — el insert en `Outbox` vive en la misma transacción ACID que el negocio | Alta — captura a nivel de log de transacciones | **Baja** — si el proceso cae entre el commit de BD y el publish a la cola, el evento se pierde |
| Acoplamiento al motor de BD | Bajo — tabla propia, contrato definido por la app | Alto — depende de tablas internas `cdc.*`, formato de LSN propietario de SQL Server | Bajo |
| Dependencias operativas extra | Ninguna (es una tabla + un worker) | Requiere **SQL Server Agent** activo y configurado en el contenedor | Requiere un broker externo siempre disponible (Kafka/RabbitMQ) |
| Control sobre la forma del evento | Total — la app decide el payload/versión del contrato | Limitado — expone el shape de la fila capturada, no un contrato de dominio | Total |
| Facilidad para demostrar resiliencia en una PoC Docker | Alta — se puede matar/reiniciar el worker y el estado vive en una tabla SQL simple | Media/baja — depende de que el Agent y el log reader sobrevivan al reinicio | Baja — es justamente el patrón que NO garantiza cero pérdida |
| Idempotencia ante reintento | Fácil — `event_id` generado por la app como clave natural | Posible pero requiere lógica adicional de tracking de LSN | Depende de cómo se implemente, usualmente ad-hoc |

## Decisión
Se adopta **Outbox Pattern**: toda escritura de negocio relevante inserta, en la misma transacción EF Core, una fila en `AuditLog` y una fila en `Outbox` (payload JSON + `event_id` + estado `Pending`). Un proceso separado (`TransactionalCore.OutboxWorker`) hace polling con `UPDLOCK, READPAST` para reclamar lotes sin bloquear al core transaccional, los publica a la landing zone (S3 — LocalStack en local, ver ADR-0005), y solo entonces marca la fila como `Processed`.

## Por qué no CDC
CDC fue la primera sugerencia obtenida al consultar un asistente de IA (ver `docs/ia-usage.md`, entrada #1) precisamente porque es la respuesta "de manual" para captura de cambios. Se descartó porque:
1. Requiere SQL Server Agent corriendo — una dependencia operativa adicional dentro de un contenedor pensado para ser minimalista.
2. El contrato de datos que viaja hacia el lakehouse queda atado al formato interno de change-tracking de SQL Server, no a un contrato de dominio versionado por la aplicación — dificulta la evolución de esquema controlada que pide el eje (b).
3. CDC está diseñado para capturar *todo* cambio (INSERT/UPDATE/DELETE) de una tabla operativa, un modelo que no calza naturalmente con un log de auditoría que es, por diseño, de solo-append.

## Por qué no un buffer asíncrono "ingenuo"
Publicar directo a una cola externa desde el código de aplicación, fuera de la transacción de BD, introduce una ventana de pérdida: si el proceso cae después del `COMMIT` de SQL Server pero antes de que el mensaje llegue al broker, el evento nunca se recupera porque no quedó persistido en ningún lado fuera de memoria. El Outbox Pattern evita esta ventana porque el "buffer" **es** la propia base transaccional.

## Consecuencias
- Se agrega una tabla `Outbox` y un proceso (`OutboxWorker`) adicional al desplegar — complejidad aceptada a cambio de cero pérdida garantizada por el motor transaccional.
- El polling agrega latencia de entrega (no es push instantáneo) — aceptable para un pipeline de auditoría/analítica, no para un caso de uso de baja latencia dura.
- Se requiere un mecanismo de "lease"/timeout sobre filas en estado `Processing` para poder recuperar lotes de un worker caído a mitad de proceso (ver demo `chaos-replay.ps1`).
