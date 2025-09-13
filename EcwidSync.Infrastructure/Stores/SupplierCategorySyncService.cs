using EcwidSync.Infrastructure.Ef;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EcwidSync.Infrastructure.Ef;
using Microsoft.EntityFrameworkCore;
public interface ISupplierCategorySyncService
{
    Task SyncAfterImportAsync(int supplierId, CancellationToken ct);
}

public sealed class SupplierCategorySyncService : ISupplierCategorySyncService
{
    private readonly EcwidDbContext _db;
    public SupplierCategorySyncService(EcwidDbContext db) => _db = db;

    public async Task SyncAfterImportAsync(int supplierId, CancellationToken ct)
    {
        // 1) Preencher/atualizar CategoryPath nos itens
        var items = await _db.SupplierItems
            .Where(i => i.SupplierId == supplierId)
            .ToListAsync(ct);

        foreach (var it in items)
            it.CategoryPath = CategoryPathBuilder.BuildPath(it.Category, it.Subcategory, it.RawJson);

        await _db.SaveChangesAsync(ct);

        // 2) Construir árvore SupplierCategories e 3) ligar folha nos itens
        // lookup existente
        var cats = await _db.SupplierCategories
            .Where(c => c.SupplierId == supplierId)
            .ToListAsync(ct);
        var byPath = cats.ToDictionary(c => c.FullPath, StringComparer.OrdinalIgnoreCase);

        foreach (var it in items.Where(x => !string.IsNullOrWhiteSpace(x.CategoryPath)))
        {
            var path = it.CategoryPath!;
            if (!byPath.TryGetValue(path, out var leaf))
            {
                // criar níveis necessários
                var parts = path.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                string acc = "";
                SupplierCategory? parent = null;
                for (int i = 0; i < parts.Length; i++)
                {
                    acc = i == 0 ? parts[0] : $"{acc}|{parts[i]}";
                    if (!byPath.TryGetValue(acc, out var node))
                    {
                        node = new SupplierCategory
                        {
                            SupplierId = supplierId,
                            ParentSupplierCategoryId = parent?.SupplierCategoryId,
                            Name = parts[i],
                            FullPath = acc,
                            UpdatedAt = DateTime.UtcNow
                        };
                        _db.SupplierCategories.Add(node);
                        await _db.SaveChangesAsync(ct); // precisamos do ID para o próximo nível
                        byPath[acc] = node;
                    }
                    parent = byPath[acc];
                }
                leaf = byPath[path];
            }

            // apontar o item para a folha
            if (it.SupplierCategoryId != leaf.SupplierCategoryId)
                it.SupplierCategoryId = leaf.SupplierCategoryId;
        }

        await _db.SaveChangesAsync(ct);
    }
}
