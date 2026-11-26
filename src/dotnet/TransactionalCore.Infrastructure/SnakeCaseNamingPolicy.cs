using System.Text;
using System.Text.Json;

namespace TransactionalCore.Infrastructure;

/// <summary>
/// El contrato del evento (ver AuditEventPayload) viaja hacia un pipeline de
/// datos en Python/Spark, donde snake_case es la convención estándar de
/// columnas — se serializa así desde el origen en vez de forzar un mapeo de
/// nombres más adelante en el job PySpark.
/// </summary>
public class SnakeCaseNamingPolicy : JsonNamingPolicy
{
    public override string ConvertName(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0)
                {
                    builder.Append('_');
                }
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
