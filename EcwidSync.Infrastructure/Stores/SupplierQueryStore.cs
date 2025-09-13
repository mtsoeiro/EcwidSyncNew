using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EcwidSync.Infrastructure.Ef;
using Microsoft.EntityFrameworkCore;

namespace EcwidSync.Infrastructure.Stores;

public sealed record SupplierOption(int SupplierId, string Key, string Name, int Items, DateTime? LastImportUtc);
public sealed record SupplierItemRow(
    long SupplierItemId,
    string SupplierCode,
    string? ManufacturerPartNo,
    string? Brand,
    string Name,
    string? Ean,
    decimal? Price,
    int? Stock1,
    int? Stock2,
    decimal? WeightKg,
    DateTime ImportedAtUtc,
    string? CategoryPath,
    int? SupplierCategoryId
);

public sealed class SupplierQueryStore
{
    private readonly IDbContextFactory<EcwidDbContext> _factory;
    public SupplierQueryStore(IDbContextFactory<EcwidDbContext> factory) => _factory = factory;

    public async Task<IReadOnlyList<SupplierOption>> GetSuppliersAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await SupplierEnsureTables.EnsureAsync(db, ct);
        var q =
            from s in db.Suppliers.AsNoTracking()
            join si in db.SupplierItems.AsNoTracking()
                on s.SupplierId equals si.SupplierId into g
            select new
            {
                s.SupplierId,
                s.Key,
                s.Name,
                Items = g.Count(),
                LastImportUtc = g.Max(x => (DateTime?)x.ImportedAt)
            };

        var data = await q.OrderBy(x => x.Name).ToListAsync(ct);

        return data
            .Select(x => new SupplierOption(x.SupplierId, x.Key, x.Name, x.Items, x.LastImportUtc))
            .ToList();
    }


    public async Task<(List<SupplierItemRow> items, int total)> GetItemsAsync( int supplierId, string? search, int take = 100, int skip = 0, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await SupplierEnsureTables.EnsureAsync(db, ct);
        var baseQ = db.SupplierItems.AsNoTracking().Where(x => x.SupplierId == supplierId);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            baseQ = baseQ.Where(x =>
                EF.Functions.Like(x.SupplierCode, s) ||
                (x.ManufacturerPartNo ?? "").Contains(search) ||
                (x.Brand ?? "").Contains(search) ||
                (x.Name).Contains(search) ||
                (x.Ean ?? "").Contains(search)
            );
        }

        var total = await baseQ.CountAsync(ct);

        var page = await baseQ
            .OrderByDescending(x => x.ImportedAt)
            .ThenBy(x => x.SupplierCode)
            .Skip(skip).Take(take)
            .Select(x => new SupplierItemRow(
    x.SupplierItemId,
    x.SupplierCode,
    x.ManufacturerPartNo,
    x.Brand,
    x.Name,
    x.Ean,
    x.Price,
    x.Stock1,
    x.Stock2,
    x.WeightKg,
 x.ImportedAt,
x.CategoryPath,
x.SupplierCategoryId
))
            .ToListAsync(ct);

        return (page, total);
    }
}
