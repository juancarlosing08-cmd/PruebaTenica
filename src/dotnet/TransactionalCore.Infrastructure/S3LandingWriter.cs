using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using TransactionalCore.Domain;

namespace TransactionalCore.Infrastructure;

/// <summary>
/// Implementación concreta de IRawLandingWriter sobre un endpoint
/// S3-compatible (LocalStack en local -- ver
/// docs/adr/0005-minio-retirado-localstack.md --, AWS S3 real en
/// producción). Mismo SDK (AWSSDK.S3) en ambos casos: solo cambia
/// LandingZoneOptions.ServiceUrl.
/// </summary>
public class S3LandingWriter : IRawLandingWriter
{
    private readonly IAmazonS3 _s3Client;
    private readonly LandingZoneOptions _options;

    public S3LandingWriter(IAmazonS3 s3Client, IOptions<LandingZoneOptions> options)
    {
        _s3Client = s3Client;
        _options = options.Value;
    }

    public async Task WriteAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        // event_id como nombre de objeto: la clave idempotente que hace que
        // el replay ante un worker caído no genere duplicados en la landing
        // zone, ni más adelante en el MERGE INTO de Iceberg (ver
        // lakehouse/ingestion/bronze_ingest.py).
        var key = $"{_options.KeyPrefix}/{message.OccurredAtUtc:yyyy-MM-dd}/{message.EventId}.json";

        var request = new PutObjectRequest
        {
            BucketName = _options.BucketName,
            Key = key,
            ContentBody = message.Payload,
            ContentType = "application/json"
        };

        await _s3Client.PutObjectAsync(request, cancellationToken);
    }
}
