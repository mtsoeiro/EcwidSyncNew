using EcwidSync.Infrastructure.Ef;
using EcwidSync.Infrastructure.Stores;
using Microsoft.EntityFrameworkCore;

public sealed record DashboardStats(
    int Categories, int Products, int Links,
    int EnabledProducts, int DisabledProducts,
    DateTime? LastProductUpdated, DateTime? LastCategoryUpdated,
    DateTime? LastProductsSyncUtc, DateTime? LastCategoriesSyncUtc);

public sealed class StatsStore
{
    private readonly IDbContextFactory<EcwidDbContext> _factory;
    public StatsStore(IDbContextFactory<EcwidDbContext> factory) => _factory = factory;
    private static Task EnsureAppStateTableAsync(EcwidDbContext db, CancellationToken ct)
        => db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID('dbo.AppState','U') IS NULL
BEGIN
    CREATE TABLE dbo.AppState (
        [Key]   NVARCHAR(64)  NOT NULL PRIMARY KEY,
        [Value] NVARCHAR(512) NOT NULL
    );
END
", ct);
    public async Task<DashboardStats> GetAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await SupplierEnsureTables.EnsureAsync(db, ct);
        await EnsureAppStateTableAsync(db, ct);
        

        var cats = await db.Categories.AsNoTracking().CountAsync(ct);
        var prods = await db.Products.AsNoTracking().CountAsync(ct);
        var links = await db.ProductCategories.AsNoTracking().CountAsync(ct);
        var enabled = await db.Products.AsNoTracking().CountAsync(p => p.Enabled, ct);
        var disabled = await db.Products.AsNoTracking().CountAsync(p => !p.Enabled, ct);

        var lastProd = await db.Products.AsNoTracking()
                            .OrderByDescending(p => p.Updated)
                            .Select(p => p.Updated)
                            .FirstOrDefaultAsync(ct);

        var lastCat = await db.Categories.AsNoTracking()
                            .OrderByDescending(c => c.Updated)
                            .Select(c => c.Updated)
                            .FirstOrDefaultAsync(ct);

        // Ler “último sync”
        DateTime? parse(string? s)
            => DateTimeOffset.TryParse(s, out var dto) ? dto.UtcDateTime : null;

        var prodSyncStr = await db.AppState.AsNoTracking()
                               .Where(x => x.Key == "ProductsLastSyncUtc")
                               .Select(x => x.Value).FirstOrDefaultAsync(ct);
        var catSyncStr = await db.AppState.AsNoTracking()
                               .Where(x => x.Key == "CategoriesLastSyncUtc")
                               .Select(x => x.Value).FirstOrDefaultAsync(ct);

        return new DashboardStats(
            cats, prods, links, enabled, disabled,
            lastProd, lastCat,
            parse(prodSyncStr), parse(catSyncStr));
    }

    public async Task SetLastSyncAsync(string key, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await SupplierEnsureTables.EnsureAsync(db, ct);   // ✔ nada de EnsureCreated()
        await db.Database.EnsureCreatedAsync(ct);

        var row = await db.AppState.FindAsync([key], ct) ?? new AppState { Key = key };
        row.Value = DateTimeOffset.UtcNow.ToString("O");

        if (db.Entry(row).State == EntityState.Detached)
            db.AppState.Add(row);

        await db.SaveChangesAsync(ct);
    }
}
