# ADR-0006: Política de retención y purga en SQL Server (cierre del ciclo de vida)

## Estado
Aceptado.

## Contexto
Los ADR 0001–0005 resuelven cómo **sacar** la auditoría de SQL Server hacia el Lakehouse sin bloqueo ni pérdida. Pero offloading, por sí solo, es **copiar**: si nadie borra del lado relacional, las tablas `AuditLog` y `Outbox` siguen creciendo exactamente igual que antes, y el problema de negocio del enunciado — *"las tablas de auditoría e hiper-logs crecen desmedidamente, degradando el rendimiento relacional y elevando los costos de infraestructura"* — **queda sin resolver**.

Esta brecha se detectó haciendo una revisión crítica del propio entregable antes de entregarlo: el pipeline funcionaba end-to-end y el README se titulaba "Retención", pero no existía ninguna pieza que efectivamente retirara el dato frío de SQL Server.

## Decisión

Un segundo `BackgroundService` en el proceso del worker (`AuditRetentionWorker`) aplica una política de ciclo de vida en dos niveles:

| Tabla | Ventana en SQL Server | Criterio de borrado |
|---|---|---|
| `AuditLog` | 30 días (configurable) | `OccurredAtUtc < corte` **Y** el evento tiene su fila de `Outbox` en estado `Processed` |
| `Outbox` | 7 días (configurable) | `Status = Processed` **Y** `OccurredAtUtc < corte` |

El resultado es una separación explícita de responsabilidades por capa de almacenamiento:

- **SQL Server = ventana caliente operativa.** Solo lo que el core transaccional necesita consultar en línea.
- **Iceberg = histórico completo y fuente de verdad para auditoría/cumplimiento.** El dato purgado de SQL Server sigue ahí, consultable con SQL.
- **Retención de *snapshots* de Iceberg (90 días, ver ADR-0004) ≠ retención del *dato*.** `expire_snapshots` solo poda metadata de versiones viejas de la tabla; las filas no se borran. Es una distinción que conviene tener clara en la defensa porque se confunde a menudo.
- **Años fríos:** en producción, una política de lifecycle de S3 mueve las particiones antiguas a clases de almacenamiento más baratas (IA/Glacier) sin que Iceberg pierda la referencia. Se documenta como paso de despliegue, no se implementa en la PoC.

### Tres invariantes de seguridad (el porqué de cada detalle)

1. **No se borra lo que no está confirmado.** La purga de `AuditLog` hace `INNER JOIN Outbox ... AND o.Status = 2`. Si el evento todavía no llegó al lakehouse (worker caído, pico de carga, S3 inaccesible), la fila **no se toca**. La purga nunca puede adelantarse al offloading.
2. **El orden importa: primero `AuditLog`, después `Outbox`.** La fila de `Outbox` en estado `Processed` *es* la prueba de que el evento se publicó. Si se depurara el Outbox primero, esa prueba desaparecería y la auditoría ya no podría borrarse nunca (o peor, con otra implementación, se borraría sin prueba). Por eso el orden está fijado en código y comentado ahí mismo.
3. **Borrado en lotes (`DELETE TOP (@batchSize)`), no masivo.** Un `DELETE` de millones de filas de auditoría escala el lock a nivel de tabla y hace crecer el log de transacciones de golpe: la propia limpieza se volvería el incidente de rendimiento que se quería evitar. Los lotes acotados (1000 filas, máximo 50 lotes por pasada) mantienen la purga como una operación de fondo, no como una ventana de mantenimiento.

## Alternativas consideradas

| Opción | Por qué no |
|---|---|
| **Job de SQL Server Agent / stored procedure** | Reintroduce la dependencia de SQL Server Agent que se descartó explícitamente en ADR-0001 para CDC. Sería incoherente evitar Agent para capturar y exigirlo para purgar. |
| **Particionamiento + `TRUNCATE PARTITION` en SQL Server** | Es la opción más eficiente a escala real (borrado por metadata, sin recorrer filas), pero requiere Enterprise + rediseño de la tabla con esquema de partición. Se documenta como la evolución natural en producción; para la PoC el borrado en lotes demuestra el mismo ciclo de vida sin ese costo. |
| **Borrar desde el propio `OutboxPublisherWorker` tras publicar** | Acoplaría dos responsabilidades con ritmos distintos (publicar es continuo y por evento; purgar es periódico y por ventana temporal) y haría que un bug en la purga pudiera frenar el offloading. Se mantuvieron como dos `BackgroundService` independientes (SRP). |

## Verificación (ejecutada contra el stack real)

```
ANTES    SQL Server: AuditLog=25, Outbox=25  |  Lakehouse silver: 25
         (1 fila de AuditLog con más de 2 días)

Worker con ventanas de 2 días (AuditLog) y 1 día (Outbox):
  "Retención aplicada: 1 filas de AuditLog anteriores a 2026-11-24 (ya
   confirmadas en el lakehouse) y 2 filas de Outbox ya procesadas"

DESPUÉS  SQL Server: AuditLog=24, Outbox=23  |  Lakehouse silver: 25
         El evento purgado (LATE-ARRIVAL-2) ya NO está en SQL Server
         y SIGUE consultable en lakehouse.silver.silver_audit_logs
```

Eso último es el punto completo del diseño en una sola línea: **el dato dejó de pesar en el motor transaccional sin dejar de existir para auditoría.**

## Consecuencias
- La ventana de retención en SQL Server es ahora una decisión de negocio/compliance explícita y configurable por entorno (`Retention__AuditLogRetentionDays`), no un efecto secundario de que nadie borre nada.
- Si el offloading se detiene por mucho tiempo, `AuditLog` crece (por diseño: es preferible a borrar sin confirmación). Eso convierte el lag del Outbox en una **métrica a monitorear** en producción: un Outbox con filas `Pending` antiguas significa que la purga está bloqueada y el crecimiento relacional volvió.
- En la PoC la purga corre al arrancar el worker (`RunOnStartup: true`) para que el efecto sea demostrable sin esperar el intervalo; en producción se dejaría solo el intervalo periódico.
