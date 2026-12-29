using Microsoft.EntityFrameworkCore;
using OrderSystem.Infrastructure.Entities;

namespace OrderSystem.Infrastructure.Data;

public sealed class OrderDbContext(DbContextOptions<OrderDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderStatusHistory> OrderStatusHistories => Set<OrderStatusHistory>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Order>(entity =>
        {
            entity.ToTable("Orders");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.OrderNumber).IsRequired().HasMaxLength(40);
            entity.HasIndex(x => x.OrderNumber).IsUnique();

            entity.Property(x => x.CustomerName).IsRequired().HasMaxLength(150);
            entity.Property(x => x.CustomerEmail).HasMaxLength(200);
            entity.Property(x => x.Note).HasMaxLength(500);
            entity.Property(x => x.FailureReason).HasMaxLength(500);

            entity.Property(x => x.Status)
                .IsRequired()
                .HasConversion<string>()
                .HasMaxLength(32);

            entity.Property(x => x.TotalAmount).HasPrecision(18, 2);
            entity.Property(x => x.RowVersion).IsRowVersion();

            entity.HasIndex(x => x.Status);
            entity.HasIndex(x => x.CreatedAtUtc);

            entity.HasMany(x => x.Items)
                .WithOne(x => x.Order)
                .HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(x => x.StatusHistories)
                .WithOne(x => x.Order)
                .HasForeignKey(x => x.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.ToTable("OrderItems");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.ProductName).IsRequired().HasMaxLength(200);
            entity.Property(x => x.Sku).HasMaxLength(64);
            entity.Property(x => x.UnitPrice).HasPrecision(18, 2);
            entity.Property(x => x.LineTotal).HasPrecision(18, 2);
        });

        modelBuilder.Entity<OrderStatusHistory>(entity =>
        {
            entity.ToTable("OrderStatusHistories");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.FromStatus)
                .HasConversion<string>()
                .HasMaxLength(32);

            entity.Property(x => x.ToStatus)
                .IsRequired()
                .HasConversion<string>()
                .HasMaxLength(32);

            entity.Property(x => x.Note).IsRequired().HasMaxLength(500);
            entity.Property(x => x.ChangedBy).IsRequired().HasMaxLength(64);

            entity.HasIndex(x => new { x.OrderId, x.ChangedAtUtc });
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("OutboxMessages");
            entity.HasKey(x => x.Id);

            entity.Property(x => x.SourceService).IsRequired().HasMaxLength(64);
            entity.Property(x => x.EventType).IsRequired().HasMaxLength(150);
            entity.Property(x => x.RoutingKey).IsRequired().HasMaxLength(150);
            entity.Property(x => x.Payload).IsRequired();
            entity.Property(x => x.LastError).HasMaxLength(1000);

            entity.HasIndex(x => new { x.SourceService, x.ProcessedAtUtc, x.CreatedAtUtc });
        });
    }
}
