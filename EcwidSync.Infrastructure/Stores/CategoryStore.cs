using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using EcwidSync.Infrastructure.Ef;

namespace EcwidSync.Infrastructure.Stores;

public sealed class CategoryStore
{
    private readonly IDbContextFactory<EcwidDbContext> _factory;
    public CategoryStore(IDbContextFactory<EcwidDbContext> factory) => _factory = factory;

    // ============================================================
    // 1) MIRROR SYNC (Upsert + purga do que não veio do Ecwid)
    //    -> usa este na sincronização
    //    -> 2 passagens: (1) garantir existência sem pai, (2) atualizar + ligar pai
    // ============================================================
    public async Task<(int upserts, int deleted)> MirrorAllFromApiAsync(
        IEcwidClient api, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await EnsureTablesAsync(db, ct);

        const int limit = 100;
        int offset = 0, total = 0, upserts = 0;

        var keep = new HashSet<int>();
        var desiredParent = new Dictionary<int, int?>(); // id -> parentId desejado

        do
        {
            var page = await api.GetCategoriesPageRawAsync(offset, limit, ct);
            total = page.total;

            using var doc = JsonDocument.Parse(page.rawJson);
            if (!doc.RootElement.TryGetProperty("items", out var items)) break;

            var rows = new List<(int Id, int? Parent, string Name, bool Enabled, int? OrderBy, int ProdCnt, DateTime Updated, string Raw)>();

            foreach (var it in items.EnumerateArray())
            {
                if (!it.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number) continue;

                var id = idEl.GetInt32();
                keep.Add(id);

                int? parent = it.TryGetProperty("parentId", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : (int?)null;
                desiredParent[id] = parent;

                var name = it.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                var enabled = GetEnabled(it);
                var orderBy = it.TryGetProperty("orderBy", out var ob) && ob.ValueKind == JsonValueKind.Number ? ob.GetInt32() : (int?)null;
                var prodCnt = GetIntOrDefault(it, "productCount", 0);
                var updated = ReadUpdatedOrCreated(it) ?? DateTime.UtcNow;
                var raw = it.GetRawText();

                rows.Add((id, parent, name, enabled, orderBy, prodCnt, updated, raw));
            }

            // ----- PASSO 1: garantir que todas as categorias existem (sem pai) -----
            var existingIds = await db.Categories.AsNoTracking()
                                 .Select(c => c.CategoryId)
                                 .ToHashSetAsync(ct);

            var toInsert = new List<Category>();
            foreach (var r in rows)
            {
                if (existingIds.Contains(r.Id)) continue;
                toInsert.Add(new Category
                {
                    CategoryId = r.Id,
                    Name = string.IsNullOrWhiteSpace(r.Name) ? "(sem nome)" : r.Name,
                    Enabled = r.Enabled,
                    OrderBy = r.OrderBy,
                    ProductCount = r.ProdCnt,
                    Updated = r.Updated,
                    RawJson = string.IsNullOrWhiteSpace(r.Raw) ? "{}" : r.Raw,
                    ParentId = null // ligar no PASSO 2
                });
                existingIds.Add(r.Id);
            }

            if (toInsert.Count > 0)
            {
                db.Categories.AddRange(toInsert);
                await db.SaveChangesAsync(ct);
            }

            // ----- PASSO 2: atualizar campos e ligar ParentId SE o pai já existir -----
            foreach (var r in rows)
            {
                var e = await db.Categories.FindAsync(new object[] { r.Id }, ct);
                if (e is null) continue;

                e.Name = string.IsNullOrWhiteSpace(r.Name) ? e.Name : r.Name;
                e.Enabled = r.Enabled;
                e.OrderBy = r.OrderBy;
                e.ProductCount = r.ProdCnt;
                e.Updated = r.Updated;
                e.RawJson = string.IsNullOrWhiteSpace(r.Raw) ? e.RawJson : r.Raw;

                int? parent = NormalizeParent(r.Parent, r.Id);
                e.ParentId = (parent.HasValue && existingIds.Contains(parent.Value)) ? parent : null;
            }

            upserts += rows.Count;
            await db.SaveChangesAsync(ct);

            offset += limit;
        }
        while (offset < total);

        // ----- FIX FINAL: depois de todas as páginas, tenta ligar os pais agora existentes -----
        if (desiredParent.Count > 0)
        {
            var all = await db.Categories.ToDictionaryAsync(c => c.CategoryId, ct);
            foreach (var (id, parentRaw) in desiredParent)
            {
                if (!all.TryGetValue(id, out var child)) continue;
                var parent = NormalizeParent(parentRaw, id);
                if (parent.HasValue && all.ContainsKey(parent.Value))
                    child.ParentId = parent;
            }
            await db.SaveChangesAsync(ct);
        }

        // ----- PURGA do que não veio do Ecwid -----
        var localIds = await db.Categories.Select(c => c.CategoryId).ToListAsync(ct);
        var toDelete = localIds.Where(id => !keep.Contains(id)).ToList();

        int deleted = 0;
        if (toDelete.Count > 0)
        {
            // como o FK é ON DELETE SET NULL, podemos remover em qualquer ordem
            var rows = db.Categories.Where(c => toDelete.Contains(c.CategoryId));
            db.Categories.RemoveRange(rows);
            deleted = await db.SaveChangesAsync(ct);
        }

        return (upserts, deleted);
    }

    // ============================================================
    // 2) UPSERT “simples” (sem apagar órfãos) — também 2 passagens
    // ============================================================
    public async Task<int> UpsertAllFromApiAsync(IEcwidClient api, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await EnsureTablesAsync(db, ct);

        const int limit = 100;
        int offset = 0, total = 0, upserts = 0;

        var desiredParent = new Dictionary<int, int?>();

        do
        {
            var page = await api.GetCategoriesPageRawAsync(offset, limit, ct);
            total = page.total;

            using var doc = JsonDocument.Parse(page.rawJson);
            if (!doc.RootElement.TryGetProperty("items", out var items)) break;

            var rows = new List<(int Id, int? Parent, string Name, bool Enabled, int? OrderBy, int ProdCnt, DateTime Updated, string Raw)>();

            foreach (var it in items.EnumerateArray())
            {
                var id = it.GetProperty("id").GetInt32();
                int? parent = it.TryGetProperty("parentId", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : (int?)null;
                desiredParent[id] = parent;

                rows.Add((
                    Id: id,
                    Parent: parent,
                    Name: it.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "",
                    Enabled: GetEnabled(it),
                    OrderBy: it.TryGetProperty("orderBy", out var ob) && ob.ValueKind == JsonValueKind.Number ? ob.GetInt32() : (int?)null,
                    ProdCnt: GetIntOrDefault(it, "productCount", 0),
                    Updated: ReadUpdatedOrCreated(it) ?? DateTime.UtcNow,
                    Raw: it.GetRawText()
                ));
            }

            var existingIds = await db.Categories.AsNoTracking()
                                 .Select(c => c.CategoryId)
                                 .ToHashSetAsync(ct);

            // Passo 1
            var toInsert = rows.Where(r => !existingIds.Contains(r.Id))
                               .Select(r => new Category
                               {
                                   CategoryId = r.Id,
                                   Name = string.IsNullOrWhiteSpace(r.Name) ? "(sem nome)" : r.Name,
                                   Enabled = r.Enabled,
                                   OrderBy = r.OrderBy,
                                   ProductCount = r.ProdCnt,
                                   Updated = r.Updated,
                                   RawJson = string.IsNullOrWhiteSpace(r.Raw) ? "{}" : r.Raw,
                                   ParentId = null
                               })
                               .ToList();

            if (toInsert.Count > 0)
            {
                db.Categories.AddRange(toInsert);
                await db.SaveChangesAsync(ct);
                foreach (var r in toInsert) existingIds.Add(r.CategoryId);
            }

            // Passo 2
            foreach (var r in rows)
            {
                var e = await db.Categories.FindAsync(new object[] { r.Id }, ct);
                if (e is null) continue;

                e.Name = string.IsNullOrWhiteSpace(r.Name) ? e.Name : r.Name;
                e.Enabled = r.Enabled;
                e.OrderBy = r.OrderBy;
                e.ProductCount = r.ProdCnt;
                e.Updated = r.Updated;
                e.RawJson = string.IsNullOrWhiteSpace(r.Raw) ? e.RawJson : r.Raw;

                int? parent = NormalizeParent(r.Parent, r.Id);
                e.ParentId = (parent.HasValue && existingIds.Contains(parent.Value)) ? parent : null;
            }

            upserts += rows.Count;
            await db.SaveChangesAsync(ct);

            offset += limit;
        }
        while (offset < total);

        // Fix final
        if (desiredParent.Count > 0)
        {
            var all = await db.Categories.ToDictionaryAsync(c => c.CategoryId, ct);
            foreach (var (id, parentRaw) in desiredParent)
            {
                if (!all.TryGetValue(id, out var child)) continue;
                var parent = NormalizeParent(parentRaw, id);
                if (parent.HasValue && all.ContainsKey(parent.Value))
                    child.ParentId = parent;
            }
            await db.SaveChangesAsync(ct);
        }

        return upserts;
    }

    // ============================================================
    // 3) Upsert por ID (liga pai só se existir)
    // ============================================================
    public async Task UpsertFromApiByIdAsync(IEcwidClient api, int id, CancellationToken ct = default)
    {
        var raw = await api.GetCategoryRawByIdAsync(id, ct);
        using var doc = JsonDocument.Parse(raw);
        var c = doc.RootElement;

        var catId = c.GetProperty("id").GetInt32();
        var parentR = c.TryGetProperty("parentId", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : (int?)null;
        var name = c.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
        var enabled = GetEnabled(c);
        var orderBy = c.TryGetProperty("orderBy", out var ob) && ob.ValueKind == JsonValueKind.Number ? ob.GetInt32() : (int?)null;
        var prodCnt = GetIntOrDefault(c, "productCount", 0);

        DateTime? updated = null;
        if (c.TryGetProperty("updated", out var u) && u.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(u.GetString(), out var dto))
            updated = dto.UtcDateTime;

        await using var db = await _factory.CreateDbContextAsync(ct);
        await EnsureTablesAsync(db, ct);

        var entity = await db.Categories.FindAsync(new object[] { catId }, ct)
                    ?? new Category { CategoryId = catId, RawJson = "{}" };

        entity.Name = name;
        entity.Enabled = enabled;
        entity.OrderBy = orderBy;
        entity.ProductCount = prodCnt;
        entity.Updated = updated ?? entity.Updated ?? DateTime.UtcNow;
        entity.RawJson = string.IsNullOrWhiteSpace(raw) ? entity.RawJson : raw;

        var parent = NormalizeParent(parentR, catId);
        if (parent.HasValue && await db.Categories.AnyAsync(x => x.CategoryId == parent.Value, ct))
            entity.ParentId = parent;
        else
            entity.ParentId = null;

        if (db.Entry(entity).State == EntityState.Detached)
            db.Categories.Add(entity);

        await db.SaveChangesAsync(ct);
    }

    // ============================================================
    // 4) Apagar localmente
    // ============================================================
    public async Task DeleteLocalAsync(int id, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var row = await db.Categories.FindAsync(new object[] { id }, ct);
        if (row is null) return;
        db.Categories.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    // ============================================================
    // Helpers
    // ============================================================

    private static async Task EnsureTablesAsync(EcwidDbContext db, CancellationToken ct)
    {
        // 1) Criar tabela se não existir (com DEFAULTs)
        await ExecSafeAsync(db, """
IF OBJECT_ID('dbo.Categories','U') IS NULL
BEGIN
    CREATE TABLE dbo.Categories(
        CategoryId   INT           NOT NULL PRIMARY KEY,
        ParentId     INT           NULL,
        Name         NVARCHAR(512) NOT NULL,
        Enabled      BIT           NOT NULL CONSTRAINT DF_Cat_Enabled DEFAULT(1),
        OrderBy      INT           NULL,
        ProductCount INT           NOT NULL CONSTRAINT DF_Cat_Prod DEFAULT(0),
        Updated      DATETIME2     NULL,
        RawJson      NVARCHAR(MAX) NOT NULL CONSTRAINT DF_Cat_Raw DEFAULT(N'{}')
    );
END
""", ct);

        // 2) Acrescentar colunas/DEFAULTs em bases antigas (idempotente)
        await ExecSafeAsync(db, """
IF COL_LENGTH('dbo.Categories','OrderBy') IS NULL
    ALTER TABLE dbo.Categories ADD OrderBy INT NULL;
""", ct);

        await ExecSafeAsync(db, """
IF COL_LENGTH('dbo.Categories','ProductCount') IS NULL
    ALTER TABLE dbo.Categories ADD ProductCount INT NOT NULL
        CONSTRAINT DF_Cat_Prod_2 DEFAULT(0) WITH VALUES;
""", ct);

        await ExecSafeAsync(db, """
IF COL_LENGTH('dbo.Categories','RawJson') IS NULL
BEGIN
    ALTER TABLE dbo.Categories
        ADD RawJson NVARCHAR(MAX) NOT NULL
            CONSTRAINT DF_Cat_Raw DEFAULT(N'{}') WITH VALUES;
END
""", ct);

        // 3) Índice + FK (self) com ON DELETE SET NULL
        await ExecSafeAsync(db, """
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_Categories_ParentId' AND object_id=OBJECT_ID('dbo.Categories'))
    CREATE INDEX IX_Categories_ParentId ON dbo.Categories(ParentId);
""", ct);

        await ExecSafeAsync(db, """
IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_Categories_Parent')
    ALTER TABLE dbo.Categories DROP CONSTRAINT FK_Categories_Parent;

-- Self-FK SEM ação em cascata (evita multiple cascade paths)
ALTER TABLE dbo.Categories
  ADD CONSTRAINT FK_Categories_Parent
  FOREIGN KEY (ParentId) REFERENCES dbo.Categories(CategoryId) ON DELETE NO ACTION;
""", ct);
    }

    static bool GetEnabled(JsonElement el)
    {
        if (!el.TryGetProperty("enabled", out var e)) return true;
        if (e.ValueKind == JsonValueKind.True) return true;
        if (e.ValueKind == JsonValueKind.False) return false;
        return true;
    }

    static int GetIntOrDefault(JsonElement el, string name, int defaultValue = 0)
        => el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number
            ? p.GetInt32()
            : defaultValue;

    private static int? NormalizeParent(int? parentId, int selfId)
        => (!parentId.HasValue || parentId <= 0 || parentId == selfId) ? null : parentId;

    /// <summary>Tenta vários formatos comuns no payload do Ecwid</summary>
    private static DateTime? ReadUpdatedOrCreated(JsonElement it)
    {
        static DateTime? TryIso(JsonElement e, string name) =>
            e.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(x.GetString(), out var dto) ? dto.UtcDateTime : null;

        static DateTime? TryEpoch(JsonElement e, string name) =>
            e.TryGetProperty(name, out var x) && x.ValueKind == JsonValueKind.Number
                ? DateTimeOffset.FromUnixTimeMilliseconds(x.GetInt64()).UtcDateTime
                : (DateTime?)null;

        return TryIso(it, "updateDate") ?? TryIso(it, "updated") ??
               TryEpoch(it, "updateTimestamp") ??
               TryIso(it, "createDate") ?? TryIso(it, "created") ??
               TryEpoch(it, "createTimestamp");
    }

    private static Task ExecSafeAsync(EcwidDbContext db, string sql, CancellationToken ct)
    {
        var safe = sql.Replace("{", "{{").Replace("}", "}}");
        return db.Database.ExecuteSqlRawAsync(safe, Array.Empty<object>(), ct);
    }

    public async Task<int> RebuildProductCountsAsync(
    bool includeChildren = true,
    bool onlyEnabledProducts = true,
    CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        // Garante que existem as tabelas (Categories/Products/ProductCategories)
        await SupplierEnsureTables.EnsureAsync(db, ct);

        var sqlDirect = """
WITH Direct AS (
    SELECT pc.CategoryId, COUNT(*) AS Cnt
    FROM dbo.ProductCategories pc
    JOIN dbo.Products p ON p.ProductId = pc.ProductId
    WHERE 1=1
      AND (CASE WHEN {0}=1 THEN IIF(p.Enabled=1,1,0) ELSE 1 END) = 1
    GROUP BY pc.CategoryId
),
Agg AS (
    SELECT CategoryId, Cnt FROM Direct
)
UPDATE c
   SET c.ProductCount = ISNULL(a.Cnt, 0)
FROM dbo.Categories c
LEFT JOIN Agg a ON a.CategoryId = c.CategoryId;
""";

        var sqlWithChildren = """
WITH Tree AS (
    SELECT CategoryId, ParentId FROM dbo.Categories
),
Paths AS (   -- cada nó e todos os seus descendentes (RootId = raiz)
    SELECT CategoryId, ParentId, CategoryId AS RootId
    FROM Tree
    UNION ALL
    SELECT t.CategoryId, t.ParentId, p.RootId
    FROM Tree t
    JOIN Paths p ON t.ParentId = p.CategoryId
),
Direct AS (
    SELECT pc.CategoryId, COUNT(*) AS Cnt
    FROM dbo.ProductCategories pc
    JOIN dbo.Products p ON p.ProductId = pc.ProductId
    WHERE 1=1
      AND (CASE WHEN {0}=1 THEN IIF(p.Enabled=1,1,0) ELSE 1 END) = 1
    GROUP BY pc.CategoryId
),
Agg AS (
    SELECT p.RootId AS CategoryId, SUM(ISNULL(d.Cnt,0)) AS Cnt
    FROM Paths p
    LEFT JOIN Direct d ON d.CategoryId = p.CategoryId
    GROUP BY p.RootId
)
UPDATE c
   SET c.ProductCount = ISNULL(a.Cnt, 0)
FROM dbo.Categories c
LEFT JOIN Agg a ON a.CategoryId = c.CategoryId;
""";

        // usa o overload com params para não haver string.Format em chavetas
        var sql = includeChildren ? sqlWithChildren : sqlDirect;
        var onlyEnabled = onlyEnabledProducts ? 1 : 0;

        // IMPORTANTE: força execução segura (nada de { } a serem formatados)
        var affected = await db.Database.ExecuteSqlRawAsync(sql, new object[] { onlyEnabled }, ct);
        return affected; // nº de linhas afetadas no UPDATE
    }

}
