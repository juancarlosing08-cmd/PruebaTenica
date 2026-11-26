namespace TransactionalCore.Infrastructure;

/// <summary>
/// Cierra el ciclo de vida del dato en el lado relacional: sin esto, el
/// offloading solo COPIA la auditoría al lakehouse y las tablas de SQL Server
/// siguen creciendo igual — es decir, el problema de negocio (degradación del
/// motor relacional y costo de infraestructura) quedaría sin resolver.
/// Ver docs/adr/0006-retencion-y-purga-sql-server.md.
/// </summary>
public interface IAuditRetentionRepository
{
    /// <summary>
    /// Borra, en lotes, filas de AuditLog anteriores al corte **solo si su
    /// evento ya está confirmado como publicado** (Outbox.Status = Processed).
    /// Esa condición es la que hace que la purga no pueda perder datos: si el
    /// evento todavía no llegó al lakehouse, no se borra de SQL Server.
    /// </summary>
    Task<int> PurgeOffloadedAuditLogAsync(
        DateTimeOffset cutoffUtc,
        int batchSize,
        int maxBatchesPerRun,
        CancellationToken cancellationToken);

    /// <summary>
    /// Borra, en lotes, filas ya procesadas del Outbox anteriores al corte.
    /// El Outbox también crece sin límite si nadie lo depura: una fila
    /// Processed ya cumplió su propósito.
    /// </summary>
    Task<int> PurgeProcessedOutboxAsync(
        DateTimeOffset cutoffUtc,
        int batchSize,
        int maxBatchesPerRun,
        CancellationToken cancellationToken);
}
