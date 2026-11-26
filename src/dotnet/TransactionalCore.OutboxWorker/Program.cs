using Amazon.S3;
using Microsoft.EntityFrameworkCore;
using TransactionalCore.Infrastructure;
using TransactionalCore.OutboxWorker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddDbContext<TransactionalCoreDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("TransactionalCore")));

builder.Services.Configure<LandingZoneOptions>(
    builder.Configuration.GetSection(LandingZoneOptions.SectionName));
builder.Services.Configure<OutboxWorkerOptions>(
    builder.Configuration.GetSection(OutboxWorkerOptions.SectionName));
builder.Services.Configure<RetentionOptions>(
    builder.Configuration.GetSection(RetentionOptions.SectionName));

builder.Services.AddSingleton<IAmazonS3>(sp =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LandingZoneOptions>>().Value;
    var s3Config = new AmazonS3Config
    {
        ServiceURL = options.ServiceUrl,
        ForcePathStyle = true // requerido por LocalStack (addressing estilo S3 "path", no "virtual-hosted")
    };
    return new AmazonS3Client(options.AccessKey, options.SecretKey, s3Config);
});

builder.Services.AddScoped<IOutboxRepository, OutboxRepository>();
builder.Services.AddScoped<IRawLandingWriter, S3LandingWriter>();
builder.Services.AddScoped<IAuditRetentionRepository, AuditRetentionRepository>();

builder.Services.AddHostedService<OutboxPublisherWorker>();
builder.Services.AddHostedService<AuditRetentionWorker>();

var host = builder.Build();
host.Run();
