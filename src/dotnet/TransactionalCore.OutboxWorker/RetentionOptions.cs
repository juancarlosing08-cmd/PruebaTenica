namespace TransactionalCore.OutboxWorker;

public class RetentionOptions
{
    public const string SectionName = "Retention";

    /// <summary>
    /// Ventana "caliente" que se conserva en SQL Server. El histórico completo
    /// vive en Iceberg — esta ventana solo cubre la consulta operativa reciente
    /// del propio core transaccional.
    /// </summary>
    public int AuditLogRetentionDays { get; set; } = 30;

    /// <summary>
    /// El Outbox es un buffer de entrega, no un archivo histórico: una fila ya
    /// publicada se puede depurar mucho antes que la auditoría.
    /// </summary>
    public int OutboxRetentionDays { get; set; } = 7;

    public int BatchSize { get; set; } = 1000;
    public int MaxBatchesPerRun { get; set; } = 50;
    public int IntervalMinutes { get; set; } = 60;

    /// <summary>
    /// Correr una pasada al arrancar. Útil para demostrar la purga sin esperar
    /// el intervalo completo (ver docs/guia-ejecucion-local.md).
    /// </summary>
    public bool RunOnStartup { get; set; } = true;
}
