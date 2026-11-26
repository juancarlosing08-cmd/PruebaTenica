namespace TransactionalCore.Domain;

/// <summary>
/// Registro de auditoría que hoy vive en SQL Server junto al core
/// transaccional. Es, deliberadamente, el tipo de tabla que este diseño
/// busca sacar de SQL Server hacia el Lakehouse (ver README, sección
/// "Impacto relacional vs. analytics").
/// </summary>
public class AuditLogEntry
{
    public long Id { get; set; }
    public Guid EventId { get; set; }
    public string EntityType { get; set; } = default!;
    public string EntityId { get; set; } = default!;
    public string Action { get; set; } = default!;
    public string? Detail { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
}
