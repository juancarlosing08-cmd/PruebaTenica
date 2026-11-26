using Microsoft.EntityFrameworkCore;
using TransactionalCore.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddDbContext<TransactionalCoreDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("TransactionalCore")));

builder.Services.AddScoped<IEventSerializer, JsonEventSerializer>();
builder.Services.AddScoped<ITransactionIngestionService, TransactionIngestionService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// Simula el "core transaccional": cada POST escribe negocio + audit log +
// outbox en una sola transacción de BD (ver TransactionIngestionService).
// No hay ningún I/O hacia el Lakehouse en este camino — eso es justamente
// lo que el OutboxWorker, como proceso separado, se encarga de desacoplar.
app.MapPost("/transactions", async (
        TransactionRequest request,
        ITransactionIngestionService ingestionService,
        CancellationToken cancellationToken) =>
    {
        var eventId = await ingestionService.RegisterTransactionAsync(
            request.AccountId, request.Amount, request.Type, cancellationToken);

        return Results.Created($"/transactions/{eventId}", new { eventId });
    })
    .WithName("RegisterTransaction")
    .WithOpenApi();

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

app.Run();

record TransactionRequest(string AccountId, decimal Amount, string Type);
