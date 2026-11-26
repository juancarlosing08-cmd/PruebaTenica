FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY NuGet.Config .
COPY TransactionalCore.Domain/TransactionalCore.Domain.csproj TransactionalCore.Domain/
COPY TransactionalCore.Infrastructure/TransactionalCore.Infrastructure.csproj TransactionalCore.Infrastructure/
COPY TransactionalCore.Api/TransactionalCore.Api.csproj TransactionalCore.Api/
RUN dotnet restore TransactionalCore.Api/TransactionalCore.Api.csproj

COPY TransactionalCore.Domain/ TransactionalCore.Domain/
COPY TransactionalCore.Infrastructure/ TransactionalCore.Infrastructure/
COPY TransactionalCore.Api/ TransactionalCore.Api/

RUN dotnet publish TransactionalCore.Api/TransactionalCore.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "TransactionalCore.Api.dll"]
