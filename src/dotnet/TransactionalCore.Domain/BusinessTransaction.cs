namespace TransactionalCore.Domain;

/// <summary>
/// Representa el "core transaccional" simulado: cada vez que se registra una
/// de estas filas, también se escribe un AuditLogEntry y un OutboxMessage en
/// la misma transacción — esa atomicidad es el punto central del eje A.
/// </summary>
public class BusinessTransaction
{
    public long Id { get; set; }
    public string AccountId { get; set; } = default!;
    public decimal Amount { get; set; }
    public string Type { get; set; } = default!;
    public DateTimeOffset CreatedAtUtc { get; set; }
}
