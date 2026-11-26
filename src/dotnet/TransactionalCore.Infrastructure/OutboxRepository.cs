using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using TransactionalCore.Domain;

namespace TransactionalCore.Infrastructure;

/// <summary>
/// Implementación sobre SQL Server. Se usa ADO.NET crudo solo para el claim
/// de lotes porque EF Core no expone `UPDATE ... WITH (UPDLOCK, READPAST)
/// OUTPUT` — una decisión pragmática: EF Core sigue siendo el dueño del
/// resto del modelo, pero esta única operación necesita control fino sobre
/// los locking hints para no bloquear al core transaccional bajo concurrencia.
/// </summary>
public class OutboxRepository : IOutboxRepository
{
    private readonly TransactionalCoreDbContext _dbContext;

    public OutboxRepository(TransactionalCoreDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var leaseExpiresAt = now.Add(leaseDuration);

        const string sql = """
            UPDATE TOP (@batchSize) o
            SET o.Status = 1,
                o.LeaseExpiresAtUtc = @leaseExpiresAt,
                o.Attempts = o.Attempts + 1
            OUTPUT inserted.Id, inserted.EventId, inserted.EventType,
                   inserted.Payload, inserted.OccurredAtUtc, inserted.Status,
                   inserted.LeaseExpiresAtUtc, inserted.Attempts
            FROM Outbox AS o WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE o.Status = 0
               OR (o.Status = 1 AND o.LeaseExpiresAtUtc < @now)
            """;

        var connection = (SqlConnection)_dbContext.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@batchSize", batchSize);
            command.Parameters.AddWithValue("@leaseExpiresAt", leaseExpiresAt);
            command.Parameters.AddWithValue("@now", now);

            var results = new List<OutboxMessage>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                results.Add(new OutboxMessage
                {
                    Id = reader.GetInt64(0),
                    EventId = reader.GetGuid(1),
                    EventType = reader.GetString(2),
                    Payload = reader.GetString(3),
                    OccurredAtUtc = reader.GetFieldValue<DateTimeOffset>(4),
                    Status = (OutboxStatus)reader.GetInt32(5),
                    LeaseExpiresAtUtc = reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                    Attempts = reader.GetInt32(7)
                });
            }

            return results;
        }
        finally
        {
            if (wasClosed)
            {
                await connection.CloseAsync();
            }
        }
    }

    public async Task MarkProcessedAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return;
        }

        await _dbContext.OutboxMessages
            .Where(o => ids.Contains(o.Id))
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(o => o.Status, OutboxStatus.Processed),
                cancellationToken);
    }
}
