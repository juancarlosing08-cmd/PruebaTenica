using System.Text.Json;

namespace TransactionalCore.Infrastructure;

public class JsonEventSerializer : IEventSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = new SnakeCaseNamingPolicy()
    };

    public string Serialize<T>(T payload) => JsonSerializer.Serialize(payload, Options);
}
