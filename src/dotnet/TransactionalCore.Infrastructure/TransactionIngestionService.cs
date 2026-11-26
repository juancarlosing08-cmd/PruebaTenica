using TransactionalCore.Domain;

namespace TransactionalCore.Infrastructure;

public class TransactionIngestionService : ITransactionIngestionService
{
    private readonly TransactionalCoreDbContext _dbContext;
    private readonly IEventSerializer _serializer;

    public TransactionIngestionService(TransactionalCoreDbContext dbContext, IEventSerializer serializer)
    {
        _dbContext = dbContext;
        _serializer = serializer;
    }

    public async Task<Guid> RegisterTransactionAsync(
        string accountId,
        decimal amount,
        string type,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var eventId = Guid.NewGuid();

        var transaction = new BusinessTransaction
        {
            AccountId = accountId,
            Amount = amount,
            Type = type,
            CreatedAtUtc = now
        };

        var auditEntry = new AuditLogEntry
        {
            EventId = eventId,
            EntityType = nameof(BusinessTransaction),
            EntityId = accountId,
            Action = type,
            Detail = $"amount={amount}",
            OccurredAtUtc = now
        };

        var payload = new AuditEventPayload(
            eventId,
            auditEntry.EntityType,
            auditEntry.EntityId,
            auditEntry.Action,
            auditEntry.Detail,
            now);

        var outboxMessage = new OutboxMessage
        {
            EventId = eventId,
            EventType = nameof(AuditEventPayload),
            Payload = _serializer.Serialize(payload),
            OccurredAtUtc = now,
            Status = OutboxStatus.Pending
        };

        // Las tres filas se agregan al mismo DbContext y se confirman con un
        // único SaveChangesAsync -> una única transacción implícita de EF
        // Core. No hay escritura externa (cola, HTTP) en este camino: el
        // "offloading" ocurre después, de forma completamente desacoplada.
        _dbContext.BusinessTransactions.Add(transaction);
        _dbContext.AuditLogEntries.Add(auditEntry);
        _dbContext.OutboxMessages.Add(outboxMessage);

        await _dbContext.SaveChangesAsync(cancellationToken);

        return eventId;
    }
}
