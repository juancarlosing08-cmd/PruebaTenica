namespace TransactionalCore.Infrastructure;

/// <summary>
/// OCP: nuevos tipos de evento de auditoría se incorporan extendiendo el
/// contrato serializado (más campos en el objeto serializado), sin tener
/// que modificar el OutboxWorker ni su loop de polling.
/// </summary>
public interface IEventSerializer
{
    string Serialize<T>(T payload);
}
