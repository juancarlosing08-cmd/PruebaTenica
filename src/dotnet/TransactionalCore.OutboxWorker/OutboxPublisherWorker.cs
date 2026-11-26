using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;
using TransactionalCore.Domain;
using TransactionalCore.Infrastructure;

namespace TransactionalCore.OutboxWorker;

/// <summary>
/// Proceso desacoplado del core transaccional (.NET Api): hace polling del
/// Outbox, publica a la landing zone y marca como procesado. Es el worker
/// que `scripts/chaos-replay.ps1` mata y reinicia para demostrar que el
/// reintento no pierde ni duplica eventos (ver ADR-0001 y README, sección
/// "Resiliencia & consistencia").
/// </summary>
public class OutboxPublisherWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutboxPublisherWorker> _logger;
    private readonly OutboxWorkerOptions _options;
    private readonly ResiliencePipeline _retryPipeline;

    public OutboxPublisherWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<OutboxWorkerOptions> options,
        ILogger<OutboxPublisherWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _options = options.Value;

        // Reintento con backoff exponencial ante fallas transitorias al
        // escribir en la landing zone (S3/LocalStack caído momentáneamente). El
        // mensaje NO se marca "Processed" hasta que esto tenga éxito, así
        // que ningún reintento agotado implica pérdida: la fila simplemente
        // vuelve a quedar disponible tras expirar su lease.
        _retryPipeline = new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                BackoffType = DelayBackoffType.Exponential,
                Delay = TimeSpan.FromSeconds(1)
            })
            .Build();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var pollInterval = TimeSpan.FromSeconds(_options.PollIntervalSeconds);
        var leaseDuration = TimeSpan.FromSeconds(_options.LeaseDurationSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(leaseDuration, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Una fila ya reclamada ("Processing") y no confirmada queda
                // con su lease intacto: el próximo ciclo (de este worker o
                // de una instancia reiniciada) la vuelve a reclamar cuando
                // el lease expire. No hace falta compensación manual.
                _logger.LogError(ex, "Error procesando lote de Outbox. Se reintentará en el próximo ciclo.");
            }

            await Task.Delay(pollInterval, stoppingToken);
        }
    }

    private async Task ProcessBatchAsync(TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var outboxRepository = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();
        var landingWriter = scope.ServiceProvider.GetRequiredService<IRawLandingWriter>();

        var batch = await outboxRepository.ClaimBatchAsync(_options.BatchSize, leaseDuration, cancellationToken);
        if (batch.Count == 0)
        {
            return;
        }

        _logger.LogInformation("Reclamados {Count} eventos de Outbox para publicar.", batch.Count);

        var processedIds = new List<long>(batch.Count);
        foreach (var message in batch)
        {
            await _retryPipeline.ExecuteAsync(
                async ct => await landingWriter.WriteAsync(message, ct),
                cancellationToken);

            processedIds.Add(message.Id);
        }

        await outboxRepository.MarkProcessedAsync(processedIds, cancellationToken);

        _logger.LogInformation("Publicados {Count} eventos a la landing zone.", processedIds.Count);
    }
}
