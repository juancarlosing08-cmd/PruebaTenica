using TransactionalCore.Domain;

namespace TransactionalCore.Infrastructure;

/// <summary>
/// Abstracción del destino "landing zone" del pipeline de Big Data (DIP: el
/// OutboxWorker depende de esta interfaz, no de un cliente S3 concreto — en
/// producción se inyecta la misma implementación apuntando a un bucket S3
/// real sin tocar el worker).
/// </summary>
public interface IRawLandingWriter
{
    /// <summary>
    /// Escribe el evento usando su EventId como clave idempotente del
    /// objeto: reintentar el mismo evento sobrescribe el mismo objeto en vez
    /// de duplicarlo en la landing zone.
    /// </summary>
    Task WriteAsync(OutboxMessage message, CancellationToken cancellationToken);
}
