using Microsoft.Extensions.Options;
using TransactionalCore.Infrastructure;

namespace TransactionalCore.OutboxWorker;

/// <summary>
/// Segundo BackgroundService del proceso, independiente del publicador
/// (SRP: uno mueve eventos hacia el lakehouse, el otro cierra el ciclo de
/// vida del lado relacional). Si este worker se cae, el offloading sigue
/// funcionando; si el publicador se cae, la purga simplemente no encuentra
/// nada confirmado que borrar — ninguno de los dos puede corromper al otro.
/// </summary>
public class AuditRetentionWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AuditRetentionWorker> _logger;
    private readonly RetentionOptions _options;

    public AuditRetentionWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<RetentionOptions> options,
        ILogger<AuditRetentionWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.RunOnStartup)
        {
            await Task.Delay(TimeSpan.FromMinutes(_options.IntervalMinutes), stoppingToken);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunRetentionPassAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // La purga es idempotente y acotada por el corte temporal: si
                // una pasada falla, la siguiente vuelve a intentar sobre el
                // mismo criterio. Nunca deja estado a medias que haya que
                // compensar.
                _logger.LogError(ex, "Error en la pasada de retención. Se reintentará en el próximo ciclo.");
            }

            await Task.Delay(TimeSpan.FromMinutes(_options.IntervalMinutes), stoppingToken);
        }
    }

    private async Task RunRetentionPassAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var retentionRepository = scope.ServiceProvider.GetRequiredService<IAuditRetentionRepository>();

        var now = DateTimeOffset.UtcNow;

        // Orden deliberado: primero AuditLog, después Outbox. La purga de
        // AuditLog usa Outbox.Status = Processed como prueba de que el evento
        // ya está en el lakehouse; si se depurara el Outbox primero, esa
        // prueba desaparecería y la auditoría nunca podría borrarse.
        var auditCutoff = now.AddDays(-_options.AuditLogRetentionDays);
        var auditDeleted = await retentionRepository.PurgeOffloadedAuditLogAsync(
            auditCutoff, _options.BatchSize, _options.MaxBatchesPerRun, cancellationToken);

        var outboxCutoff = now.AddDays(-_options.OutboxRetentionDays);
        var outboxDeleted = await retentionRepository.PurgeProcessedOutboxAsync(
            outboxCutoff, _options.BatchSize, _options.MaxBatchesPerRun, cancellationToken);

        if (auditDeleted > 0 || outboxDeleted > 0)
        {
            _logger.LogInformation(
                "Retención aplicada: {AuditDeleted} filas de AuditLog anteriores a {AuditCutoff:u} " +
                "(ya confirmadas en el lakehouse) y {OutboxDeleted} filas de Outbox ya procesadas " +
                "anteriores a {OutboxCutoff:u}.",
                auditDeleted, auditCutoff, outboxDeleted, outboxCutoff);
        }
        else
        {
            _logger.LogInformation(
                "Retención: nada para purgar (cortes: AuditLog < {AuditCutoff:u}, Outbox < {OutboxCutoff:u}).",
                auditCutoff, outboxCutoff);
        }
    }
}
