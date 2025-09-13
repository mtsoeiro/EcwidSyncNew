using Microsoft.EntityFrameworkCore;
using System.Reflection.Emit;

namespace EcwidSync.Infrastructure.Ef;

public sealed class EcwidDbContext : DbContext
{

    public DbSet<SupplierCategory> SupplierCategories => Set<SupplierCategory>();
    public DbSet<CategoryMapping> CategoryMappings => Set<CategoryMapping>();
    public EcwidDbContext(DbContextOptions<EcwidDbContext> options) : base(options) { }

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<AppState> AppState => Set<AppState>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<SupplierItem> SupplierItems => Set<SupplierItem>();
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Category>(e =>
        {
            e.ToTable("Categories");

            e.HasKey(x => x.CategoryId);
            e.Property(x => x.CategoryId).ValueGeneratedNever();

            e.Property(x => x.ParentId);
            e.HasIndex(x => x.ParentId);

            e.Property(x => x.Name)
                .HasMaxLength(512)
                .IsRequired();

            e.Property(x => x.Enabled)
                .HasDefaultValue(true)
                .IsRequired();                     // <-- força NOT NULL via migrations

            e.Property(x => x.OrderBy)
                .IsRequired(false);

            e.Property(x => x.ProductCount)
                .HasDefaultValue(0);               // int já é NOT NULL pelo tipo CLR

            e.Property(x => x.Updated)
                .HasColumnType("datetime2")
                .IsRequired(false);

            e.Property(x => x.RawJson)
                .HasColumnType("nvarchar(max)")
                .IsRequired();

            e.HasIndex(x => x.Enabled);
            e.HasIndex(x => new { x.ParentId, x.OrderBy, x.Name });
        });



        b.Entity<Product>(e =>
        {
            e.HasKey(x => x.ProductId);
            e.Property(x => x.ProductId).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(512).IsRequired();
            e.Property(x => x.Sku).HasMaxLength(128);
            e.Property(x => x.Price).HasColumnType("decimal(18,2)");
            e.Property(x => x.CompareToPrice).HasColumnType("decimal(18,2)");
            e.Property(x => x.RawJson).IsRequired();
            e.HasIndex(x => x.Sku);
            e.HasIndex(x => x.Enabled);
            e.HasIndex(x => x.Updated);
        });

        // Relação Produto–Categoria (tabela de junção)
        b.Entity<ProductCategory>(e =>
        {
            e.HasKey(x => new { x.ProductId, x.CategoryId });
            e.HasIndex(x => x.CategoryId);
        });

        b.Entity<AppState>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
            e.Property(x => x.Value).HasMaxLength(512).IsRequired();
        });

        b.Entity<Supplier>()
            .HasIndex(x => x.Key).IsUnique();

        b.Entity<SupplierItem>()
            .HasIndex(x => new { x.SupplierId, x.SupplierCode })
            .IsUnique();

        b.Entity<CategoryMapping>()
        .HasKey(x => new { x.SupplierId, x.SupplierCategoryId });
    }
}
