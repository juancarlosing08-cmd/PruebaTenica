namespace TransactionalCore.Domain;

public enum OutboxStatus
{
    Pending = 0,
    Processing = 1,
    Processed = 2
}

/// <summary>
/// Fila del Outbox Pattern: se inserta en la misma transacción EF Core que el
/// negocio y el audit log, para garantizar que un evento nunca se pierda
/// aunque el publicador asíncrono (OutboxWorker) esté caído.
/// </summary>
public class OutboxMessage
{
    public long Id { get; set; }

    /// <summary>
    /// Clave de idempotencia: el mismo evento, reintentado N veces por el
    /// worker, siempre llega al lakehouse con este mismo identificador.
    /// </summary>
    public Guid EventId { get; set; }

    public string EventType { get; set; } = default!;
    public string Payload { get; set; } = default!;
    public DateTimeOffset OccurredAtUtc { get; set; }

    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;

    /// <summary>
    /// Lease: mientras un worker tiene la fila en "Processing", otros workers
    /// no la reclaman. Si el proceso cae, el lease expira y la fila vuelve a
    /// quedar disponible para reintento sin intervención manual.
    /// </summary>
    public DateTimeOffset? LeaseExpiresAtUtc { get; set; }

    public int Attempts { get; set; }
}
