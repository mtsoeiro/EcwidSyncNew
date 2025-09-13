// Infrastructure/Stores/CategoryQueryStore.cs
using EcwidSync.Infrastructure.Ef;
using EcwidSync.Infrastructure.Models;
using Microsoft.EntityFrameworkCore;

namespace EcwidSync.Infrastructure.Stores;

public sealed class CategoryQueryStore
{
    private readonly IDbContextFactory<EcwidDbContext> _factory;
    public CategoryQueryStore(IDbContextFactory<EcwidDbContext> factory) => _factory = factory;

    public async Task<List<CategoryListItem>> GetAsync( string? search, bool onlyEnabled, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        
        // base (sem tracking)
        IQueryable<Category> cats = db.Categories.AsNoTracking();

        if (onlyEnabled)
            cats = cats.Where(c => c.Enabled);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();

            if (int.TryParse(s, out var id))
            {
                // pesquisa numérica por ID e parent
                cats = cats.Where(c => c.CategoryId == id || c.ParentId == id);
            }
            else
            {
                // pesquisa textual por nome
                var like = $"%{s}%";
                cats = cats.Where(c => EF.Functions.Like(c.Name, like));
            }
        }

        // LEFT JOIN ProductCategories e GROUP BY para contar numa única query
        var query =
            from c in cats
            join pc in db.ProductCategories.AsNoTracking()
                 on c.CategoryId equals pc.CategoryId into g
            orderby c.Name
            select new CategoryListItem(
                c.CategoryId,
                c.ParentId,
                c.Name,
                c.Enabled,
                g.Count(),      // ProductCount
                c.Updated
            );

        return await query.ToListAsync(ct);
    }
}
