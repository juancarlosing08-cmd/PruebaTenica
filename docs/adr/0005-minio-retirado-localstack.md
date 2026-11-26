# ADR-0005: LocalStack S3 en vez de MinIO como object storage local

## Estado
Aceptado. Decisión tomada **durante la construcción de la PoC**, no en la fase de diseño — se documenta igual porque es exactamente el tipo de decisión que esta prueba pide saber defender.

## Contexto
El diseño original (ADR-0001 a 0004) especificaba MinIO como el object storage S3-compatible local, tanto para la landing zone del `OutboxWorker` como para el warehouse de Iceberg detrás del catálogo REST. Al levantar el `docker-compose.yml` por primera vez con Docker real, `docker pull minio/minio:latest` falló con `pull access denied for minio/minio, repository does not exist or may require 'docker login'`.

Investigando el error (no es un problema transitorio de red): MinIO retiró sus imágenes del namespace público de Docker Hub en 2025 como parte de una decisión de negocio — la compañía discontinuó la distribución gratuita de imágenes de contenedor de su servidor community, empujando a los usuarios hacia su producto comercial (AIStor). Se confirmó que incluso Quay.io (su propio registro) devuelve `401 Unauthorized` en pulls anónimos de `minio/minio` y `minio/mc`. Es decir: **la pieza de infraestructura que el diseño asumía como "la" opción obvia de object storage local dejó de estar disponible gratuitamente entre el momento del diseño y el momento de la ejecución** — un recordatorio de que ninguna decisión de arquitectura es permanente, incluso cuando parece la más estándar del mercado.

## Opciones evaluadas como reemplazo
Se probó, en esta misma sesión, cuáles alternativas S3-compatibles sí se pueden descargar sin autenticación:

| Opción | ¿Pull anónimo funciona? | Peso/complejidad | Fidelidad a la API de S3 que usan AWSSDK.S3 (.NET) y S3FileIO (Iceberg/Spark) |
|---|---|---|---|
| `minio/minio` (Docker Hub) | No (401/retirado) | — | — |
| `quay.io/minio/minio` | No (401) | — | — |
| `dxflrs/garage` | Sí | Muy liviano (un solo layer) | Buena para operaciones básicas, pero requiere bootstrap manual de clúster (`garage layout assign/apply`) incluso en un solo nodo, y su compatibilidad con casos borde de la API S3 (multipart, list-objects-v2) no está tan probada con AWSSDK.S3/S3FileIO como la de LocalStack |
| `localstack/localstack` | Sí | Más pesado (emula más de lo que necesitamos) | Muy alta — es la reimplementación de referencia de las APIs de AWS, usada ampliamente junto a AWS SDKs y a Iceberg/Spark en tutoriales y en CI de terceros |

## Decisión
Se reemplaza MinIO por **LocalStack** (solo el servicio `s3`, vía `SERVICES=s3`), tanto para la landing zone del Outbox como para el warehouse de Iceberg. Se prefirió sobre Garage por **fidelidad de compatibilidad con la API de S3** sobre minimalismo de peso de imagen: el objetivo de esta PoC es demostrar que el diseño funciona con un S3 real en producción, y LocalStack es, por diseño, el emulador que más fielmente reproduce el comportamiento real de S3 frente a un SDK de AWS (.NET AWSSDK.S3 y el S3FileIO de Iceberg), reduciendo el riesgo de "funciona en la PoC, falla en AWS real" por una diferencia de comportamiento del emulador.

## Nota adicional (misma sesión): LocalStack `latest` también exige licencia

Al levantar `localstack/localstack:latest` por primera vez con Docker real, el contenedor arrancó y murió de inmediato (exit code 55) con el mensaje `License activation failed! Please set the LOCALSTACK_AUTH_TOKEN variable`. Es decir, la etiqueta `latest` de LocalStack **ya no corresponde a la edición community gratuita** en todos los casos — exige un token de licencia. Se verificó en esta misma sesión que fijar una versión concreta y algo anterior, `localstack/localstack:3.8.1`, sí arranca sin token y queda `Ready.` sirviendo S3 con normalidad. Se fijó esa versión en `docker-compose.yml` en lugar de `latest`.

Esto refuerza el punto del cierre de este ADR: **nunca asumir que una etiqueta `latest` de una herramienta "estándar" sigue siendo la edición gratuita** — se verifica arrancando el contenedor real, y se fija (`pin`) una versión concreta conocida como funcional, precisamente para no quedar expuesto a que el proveedor cambie qué hay detrás de `latest` sin aviso.

## Consecuencias
- Las credenciales en local pasan de un usuario/password de MinIO a las credenciales dummy universales de LocalStack (`test`/`test`), que no se validan — simplifica la configuración local pero se documenta explícitamente para que no se confunda con una práctica de seguridad real (en AWS real, las credenciales sí se validan).
- El endpoint cambia de `:9000` (MinIO) a `:4566` (puerto "edge" único de LocalStack, que multiplexa todos los servicios de AWS que emula).
- Ningún código de aplicación cambia más allá de la URL de endpoint: `IRawLandingWriter`/`S3LandingWriter` (.NET) y `spark_session.py` (PySpark) ya estaban escritos contra la interfaz estándar de S3 vía `AWSSDK.S3` y `S3FileIO` respectivamente — exactamente el mismo desacoplamiento (DIP) que permite apuntar a AWS S3 real en producción sin tocar el worker ni los jobs, ahora probado también al cambiar el propio emulador local.
- Se deja como nota para quien retome este repo: si en el futuro LocalStack también restringe su distribución gratuita, el patrón a seguir es el mismo documentado acá — verificar con un `docker pull` real antes de asumir que una imagen "estándar" sigue siendo pública, y comparar alternativas por fidelidad de API, no solo por nombre más conocido.
