FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY NuGet.Config .
COPY TransactionalCore.Domain/TransactionalCore.Domain.csproj TransactionalCore.Domain/
COPY TransactionalCore.Infrastructure/TransactionalCore.Infrastructure.csproj TransactionalCore.Infrastructure/
COPY TransactionalCore.OutboxWorker/TransactionalCore.OutboxWorker.csproj TransactionalCore.OutboxWorker/
RUN dotnet restore TransactionalCore.OutboxWorker/TransactionalCore.OutboxWorker.csproj

COPY TransactionalCore.Domain/ TransactionalCore.Domain/
COPY TransactionalCore.Infrastructure/ TransactionalCore.Infrastructure/
COPY TransactionalCore.OutboxWorker/ TransactionalCore.OutboxWorker/

RUN dotnet publish TransactionalCore.OutboxWorker/TransactionalCore.OutboxWorker.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "TransactionalCore.OutboxWorker.dll"]
