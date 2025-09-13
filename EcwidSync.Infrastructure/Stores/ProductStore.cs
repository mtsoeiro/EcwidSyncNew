using System.Text.Json;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using EcwidSync.Infrastructure.Ef;

namespace EcwidSync.Infrastructure.Stores;

public sealed class ProductStore
{
    private readonly IDbContextFactory<EcwidDbContext> _factory;
    public ProductStore(IDbContextFactory<EcwidDbContext> factory) => _factory = factory;

    public async Task<(int products, int links)> UpsertAllFromApiAsync(IEcwidClient api, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);

        // Garante as tabelas exigidas por este store
        await EnsureTablesAsync(db, ct);

        // Cache dos CategoryId existentes para evitar violar FK
        var existingCategoryIds = new HashSet<int>(
            await db.Categories.AsNoTracking()
                               .Select(c => c.CategoryId)
                               .ToListAsync(ct));

        const int limit = 100;
        int offset = 0, total = 0;
        int upserts = 0, linkRows = 0;

        do
        {
            var page = await api.GetProductsPageRawAsync(offset, limit, ct);
            total = page.total;

            using var doc = JsonDocument.Parse(page.rawJson);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                break;

            foreach (var it in items.EnumerateArray())
            {
                // ---------- UPSERT DO PRODUTO ----------
                var id = it.GetProperty("id").GetInt32();
                var p = await db.Products.FindAsync(new object?[] { id }, ct) ?? new Product { ProductId = id };

                p.Sku = it.TryGetProperty("sku", out var sku) ? sku.GetString() : null;
                p.Name = it.TryGetProperty("name", out var nm) ? (nm.GetString() ?? "") : "";

                p.Price = it.TryGetProperty("price", out var pr) && pr.ValueKind == JsonValueKind.Number
                            ? (pr.TryGetDecimal(out var d) ? d : (decimal)pr.GetDouble())
                            : 0m;

                p.CompareToPrice = it.TryGetProperty("compareToPrice", out var ctp) && ctp.ValueKind == JsonValueKind.Number
                            ? (ctp.TryGetDecimal(out var dc) ? dc : (decimal)ctp.GetDouble())
                            : null;

                p.Enabled = it.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;

                p.TrackInventory = it.TryGetProperty("trackInventory", out var ti)
     ? ToBoolOrDefault(ti, def: false)
     : false;

                p.Quantity = it.TryGetProperty("quantity", out var q) && q.ValueKind == JsonValueKind.Number
                                ? q.GetInt32()
                                : (int?)null;

                p.Updated = ReadUpdatedOrCreated(it);
                p.RawJson = it.GetRawText();

                if (db.Entry(p).State == EntityState.Detached)
                    db.Products.Add(p);

                upserts++;

                // ---------- LINKS PRODUTO-CATEGORIA ----------
                // ids vindos do JSON (todos os formatos) + sem duplicados
                var categoryIds = ReadCategoryIds(it).Distinct().ToArray();

                // filtra só os que existem na BD para não violar FK
                var validIds = categoryIds.Where(cid => existingCategoryIds.Contains(cid)).ToArray();

                // limpa ligações antigas deste produto
                var olds = db.ProductCategories.Where(x => x.ProductId == id);
                db.ProductCategories.RemoveRange(olds);

                // insere as atuais (válidas)
                foreach (var cid in validIds)
                    db.ProductCategories.Add(new ProductCategory { ProductId = id, CategoryId = cid });

                linkRows += validIds.Length;
            }

            await db.SaveChangesAsync(ct);
            offset += limit;

        } while (offset < total);

        return (upserts, linkRows);
    }

    // === Helpers =================================================================

    // Tenta várias formas de data; se não existir update, usa create como fallback
    private static DateTime? ReadUpdatedOrCreated(JsonElement it)
    {
        static DateTime? TryIso(JsonElement e, string name) =>
            e.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(x.GetString(), out var dto) ? dto.UtcDateTime : null;

        static DateTime? TryEpoch(JsonElement e, string name) =>
            e.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeMilliseconds(x.GetInt64()).UtcDateTime
                : (DateTime?)null;

        return
            // preferimos updated…
            TryIso(it, "updateDate") ??
            TryIso(it, "updated") ??
            TryEpoch(it, "updateTimestamp") ??
            // …mas caímos para created se não houver update
            TryIso(it, "createDate") ??
            TryIso(it, "created") ??
            TryEpoch(it, "createTimestamp");
    }

    // Lê ids de categoria nos formatos comuns do Ecwid
    private static IEnumerable<int> ReadCategoryIds(JsonElement it)
    {
        // 1) categories: [ 1, 2, 3 ]  (números)
        if (it.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in cats.EnumerateArray())
            {
                if (c.ValueKind == JsonValueKind.Number)
                {
                    yield return c.GetInt32();
                    continue;
                }

                // 2) categories: [ { "id": 1 }, ... ]  (objetos)
                if (c.ValueKind == JsonValueKind.Object &&
                    c.TryGetProperty("id", out var id) &&
                    id.ValueKind == JsonValueKind.Number)
                {
                    yield return id.GetInt32();
                }
            }
        }

        // 3) categoryIds: [ 1, 2, 3 ]
        if (it.TryGetProperty("categoryIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in ids.EnumerateArray())
                if (v.ValueKind == JsonValueKind.Number)
                    yield return v.GetInt32();
        }

        // 4) defaultCategoryId: 1
        if (it.TryGetProperty("defaultCategoryId", out var def) && def.ValueKind == JsonValueKind.Number)
            yield return def.GetInt32();
    }

    private static async Task EnsureTablesAsync(EcwidDbContext db, CancellationToken ct)
    {
        // Products
        await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID('dbo.Products','U') IS NULL
BEGIN
    CREATE TABLE dbo.Products (
        ProductId       INT            NOT NULL PRIMARY KEY,
        Sku             NVARCHAR(128)  NULL,
        Name            NVARCHAR(512)  NOT NULL,
        Price           DECIMAL(18,2)  NOT NULL CONSTRAINT DF_Products_Price DEFAULT(0),
        CompareToPrice  DECIMAL(18,2)  NULL,
        Enabled         BIT            NOT NULL CONSTRAINT DF_Products_Enabled DEFAULT(1),
        TrackInventory  BIT            NULL,
        Quantity        INT            NULL,
        Updated         DATETIME2      NULL,
        RawJson         NVARCHAR(MAX)  NOT NULL
    );
END
", ct);

        // ProductCategories (FKs para Products e Categories)
        await db.Database.ExecuteSqlRawAsync(@"
IF OBJECT_ID('dbo.ProductCategories','U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductCategories (
        ProductId  INT NOT NULL,
        CategoryId INT NOT NULL,
        CONSTRAINT PK_ProductCategories PRIMARY KEY (ProductId, CategoryId),
        CONSTRAINT FK_PC_Products   FOREIGN KEY (ProductId)  REFERENCES dbo.Products(ProductId)   ON DELETE CASCADE,
        CONSTRAINT FK_PC_Categories FOREIGN KEY (CategoryId) REFERENCES dbo.Categories(CategoryId) ON DELETE CASCADE
    );
END
", ct);
    }

    // helper local
    static bool ToBoolOrDefault(JsonElement e, bool def = false)
    {
        return e.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => e.GetString() switch
            {
                null => def,
                var s when s.Equals("NONE", StringComparison.OrdinalIgnoreCase) => false, // Ecwid: sem gestão
                var s when s.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
                "0" => false,
                _ => true
            },
            JsonValueKind.Number => e.TryGetInt32(out var n) ? n != 0 : def,
            _ => def
        };
    }

}
