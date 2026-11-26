using TransactionalCore.Domain;

namespace TransactionalCore.Infrastructure;

public interface IOutboxRepository
{
    /// <summary>
    /// Reclama hasta <paramref name="batchSize"/> eventos "Pending" o con
    /// lease vencido (worker anterior caído), marcándolos "Processing" con
    /// un nuevo lease. Usa UPDLOCK/READPAST para que múltiples instancias
    /// del worker puedan correr en paralelo sin reclamar la misma fila ni
    /// bloquear al core transaccional, que solo hace INSERT.
    /// </summary>
    Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken);

    Task MarkProcessedAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken);
}
