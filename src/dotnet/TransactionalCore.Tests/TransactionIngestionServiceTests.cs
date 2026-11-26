using Microsoft.EntityFrameworkCore;
using TransactionalCore.Domain;
using TransactionalCore.Infrastructure;
using Xunit;

namespace TransactionalCore.Tests;

public class TransactionIngestionServiceTests
{
    private static TransactionalCoreDbContext CreateInMemoryContext()
    {
        var options = new DbContextOptionsBuilder<TransactionalCoreDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new TransactionalCoreDbContext(options);
    }

    [Fact]
    public async Task RegisterTransactionAsync_WritesBusinessTransactionAuditAndOutbox_InOneUnitOfWork()
    {
        await using var dbContext = CreateInMemoryContext();
        var sut = new TransactionIngestionService(dbContext, new JsonEventSerializer());

        var eventId = await sut.RegisterTransactionAsync("ACC-1", 150.00m, "Deposit", CancellationToken.None);

        Assert.Single(dbContext.BusinessTransactions);
        Assert.Single(dbContext.AuditLogEntries);

        var outboxMessage = Assert.Single(dbContext.OutboxMessages);
        Assert.Equal(eventId, outboxMessage.EventId);
        Assert.Equal(OutboxStatus.Pending, outboxMessage.Status);
        Assert.Contains("\"event_id\"", outboxMessage.Payload);
    }

    [Fact]
    public async Task RegisterTransactionAsync_EachCall_ProducesAUniqueIdempotencyKey()
    {
        await using var dbContext = CreateInMemoryContext();
        var sut = new TransactionIngestionService(dbContext, new JsonEventSerializer());

        var firstEventId = await sut.RegisterTransactionAsync("ACC-1", 10m, "Deposit", CancellationToken.None);
        var secondEventId = await sut.RegisterTransactionAsync("ACC-1", 10m, "Deposit", CancellationToken.None);

        Assert.NotEqual(firstEventId, secondEventId);
        Assert.Equal(2, dbContext.OutboxMessages.Count());
    }
}
