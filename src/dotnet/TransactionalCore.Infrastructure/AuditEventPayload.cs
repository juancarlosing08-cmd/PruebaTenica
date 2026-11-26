namespace TransactionalCore.Infrastructure;

/// <summary>
/// Contrato versionado de evento de auditoría hacia el Lakehouse. A
/// diferencia de CDC (que expone el formato interno de SQL Server), este
/// contrato lo define y versiona la aplicación — ver ADR-0001.
/// </summary>
public record AuditEventPayload(
    Guid EventId,
    string EntityType,
    string EntityId,
    string Action,
    string? Detail,
    DateTimeOffset OccurredAtUtc,
    int SchemaVersion = 1);
