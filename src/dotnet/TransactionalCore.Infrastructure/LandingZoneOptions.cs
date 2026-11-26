namespace TransactionalCore.Infrastructure;

/// <summary>
/// Options pattern: toda la configuración de conexión a la landing zone
/// (LocalStack local hoy, S3 real en producción) vive acá, inyectada vía
/// IOptions&lt;LandingZoneOptions&gt; — ningún valor hardcodeado en el
/// código del worker.
/// </summary>
public class LandingZoneOptions
{
    public const string SectionName = "LandingZone";

    public string ServiceUrl { get; set; } = "http://localhost:4566";
    public string AccessKey { get; set; } = default!;
    public string SecretKey { get; set; } = default!;
    public string BucketName { get; set; } = "raw-landing";
    public string KeyPrefix { get; set; } = "audit-events";
}
