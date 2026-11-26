namespace TransactionalCore.Infrastructure;

public interface ITransactionIngestionService
{
    /// <summary>
    /// Registra una transacción de negocio + su audit log + su evento de
    /// Outbox en una única transacción atómica de SQL Server. Si el commit
    /// no ocurre, ninguna de las tres filas existe: no hay estado parcial
    /// que el OutboxWorker pueda leer a medias.
    /// </summary>
    Task<Guid> RegisterTransactionAsync(
        string accountId,
        decimal amount,
        string type,
        CancellationToken cancellationToken);
}
