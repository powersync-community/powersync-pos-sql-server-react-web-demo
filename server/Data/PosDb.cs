using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace PosApi.Data;

public class Product
{
    public Guid Id { get; set; }
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public decimal Price { get; set; }
    public bool Active { get; set; }
}

public class Sale
{
    public Guid Id { get; set; }
    public Guid StoreId { get; set; }
    public required string TerminalId { get; set; }
    public DateTime SoldAt { get; set; }
    public decimal Total { get; set; }
    public required string Kind { get; set; }
    public Guid? OriginalSaleId { get; set; }
    public List<SaleLine> Lines { get; set; } = [];
}

public class SaleLine
{
    public Guid Id { get; set; }
    public Guid SaleId { get; set; }
    public Guid StoreId { get; set; }
    public Guid ProductId { get; set; }
    public int Qty { get; set; }
    public decimal UnitPrice { get; set; }
}

/// <summary>EF Core over the tables in db/init.sql (no EF migrations: the schema is SQL the repo owns).</summary>
public class PosDb(DbContextOptions<PosDb> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<SaleLine> SaleLines => Set<SaleLine>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<decimal>().HavePrecision(10, 2); // DECIMAL(10,2)

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>().ToTable("products");
        modelBuilder.Entity<SaleLine>().ToTable("sale_lines");
        modelBuilder.Entity<Sale>(e =>
        {
            e.ToTable("sales");
            e.HasMany(s => s.Lines).WithOne().HasForeignKey(l => l.SaleId);
            // IDs and sold_at come from the database defaults (NEWID(), SYSUTCDATETIME()), not from EF.
            e.Property(s => s.Id).HasDefaultValueSql("NEWID()");
            e.Property(s => s.SoldAt).HasDefaultValueSql("SYSUTCDATETIME()");
        });
        modelBuilder.Entity<SaleLine>().Property(l => l.Id).HasDefaultValueSql("NEWID()");

        // sold_at is stored as UTC. Mark it as UTC when reading, so it serializes with a "Z".
        var utc = new ValueConverter<DateTime, DateTime>(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name)); // StoreId → store_id
                if (property.ClrType == typeof(DateTime))
                    property.SetValueConverter(utc);
            }
        }
    }
}
