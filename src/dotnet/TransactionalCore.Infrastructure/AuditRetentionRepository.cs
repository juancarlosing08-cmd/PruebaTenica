using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace TransactionalCore.Infrastructure;

public class AuditRetentionRepository : IAuditRetentionRepository
{
    // DELETE TOP (@batchSize): la purga se hace en lotes a propósito. Un
    // DELETE masivo sobre millones de filas de auditoría escala el lock a
    // nivel de tabla y hace crecer el log de transacciones de golpe — es
    // decir, la propia limpieza se convertiría en el incidente de
    // rendimiento que se quería evitar.
    private const string PurgeAuditLogSql = """
        DELETE TOP (@batchSize) a
        FROM AuditLog AS a
        INNER JOIN Outbox AS o ON o.EventId = a.EventId
        WHERE a.OccurredAtUtc < @cutoff
          AND o.Status = 2;
        """;

    private const string PurgeOutboxSql = """
        DELETE TOP (@batchSize) FROM Outbox
        WHERE Status = 2
          AND OccurredAtUtc < @cutoff;
        """;

    private readonly TransactionalCoreDbContext _dbContext;

    public AuditRetentionRepository(TransactionalCoreDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<int> PurgeOffloadedAuditLogAsync(
        DateTimeOffset cutoffUtc,
        int batchSize,
        int maxBatchesPerRun,
        CancellationToken cancellationToken) =>
        DeleteInBatchesAsync(PurgeAuditLogSql, cutoffUtc, batchSize, maxBatchesPerRun, cancellationToken);

    public Task<int> PurgeProcessedOutboxAsync(
        DateTimeOffset cutoffUtc,
        int batchSize,
        int maxBatchesPerRun,
        CancellationToken cancellationToken) =>
        DeleteInBatchesAsync(PurgeOutboxSql, cutoffUtc, batchSize, maxBatchesPerRun, cancellationToken);

    private async Task<int> DeleteInBatchesAsync(
        string sql,
        DateTimeOffset cutoffUtc,
        int batchSize,
        int maxBatchesPerRun,
        CancellationToken cancellationToken)
    {
        var connection = (SqlConnection)_dbContext.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            var totalDeleted = 0;
            for (var batch = 0; batch < maxBatchesPerRun; batch++)
            {
                await using var command = new SqlCommand(sql, connection);
                command.Parameters.AddWithValue("@batchSize", batchSize);
                command.Parameters.AddWithValue("@cutoff", cutoffUtc);

                var deleted = await command.ExecuteNonQueryAsync(cancellationToken);
                totalDeleted += deleted;

                if (deleted < batchSize)
                {
                    break;
                }
            }

            return totalDeleted;
        }
        finally
        {
            if (wasClosed)
            {
                await connection.CloseAsync();
            }
        }
    }
}
