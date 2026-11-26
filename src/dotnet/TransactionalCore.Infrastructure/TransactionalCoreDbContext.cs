using Microsoft.EntityFrameworkCore;
using TransactionalCore.Domain;

namespace TransactionalCore.Infrastructure;

public class TransactionalCoreDbContext : DbContext
{
    public TransactionalCoreDbContext(DbContextOptions<TransactionalCoreDbContext> options)
        : base(options)
    {
    }

    public DbSet<BusinessTransaction> BusinessTransactions => Set<BusinessTransaction>();
    public DbSet<AuditLogEntry> AuditLogEntries => Set<AuditLogEntry>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BusinessTransaction>(e =>
        {
            e.ToTable("BusinessTransactions");
            e.HasKey(x => x.Id);
            e.Property(x => x.AccountId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Type).HasMaxLength(32).IsRequired();
            e.Property(x => x.Amount).HasColumnType("decimal(18,2)");
        });

        modelBuilder.Entity<AuditLogEntry>(e =>
        {
            e.ToTable("AuditLog");
            e.HasKey(x => x.Id);
            e.Property(x => x.EntityType).HasMaxLength(64).IsRequired();
            e.Property(x => x.EntityId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Action).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.OccurredAtUtc);
        });

        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("Outbox");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.EventId).IsUnique();
            // Índice que soporta el polling del worker: reclamar lotes
            // "Pending" o con lease vencido, ordenados por antigüedad.
            e.HasIndex(x => new { x.Status, x.LeaseExpiresAtUtc });
            e.Property(x => x.EventType).HasMaxLength(128).IsRequired();
            e.Property(x => x.Payload).IsRequired();
        });
    }
}
