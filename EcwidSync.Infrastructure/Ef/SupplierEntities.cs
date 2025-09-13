using System;
using Microsoft.EntityFrameworkCore;

namespace EcwidSync.Infrastructure.Ef;

public class Supplier
{
    public int SupplierId { get; set; }
    public string Key { get; set; } = "";     // "EET", "TEC", etc.
    public string Name { get; set; } = "";
}

public class SupplierItem
{
    public long SupplierItemId { get; set; }

    public int SupplierId { get; set; }
    public string SupplierCode { get; set; } = "";        // Ex: Item No. / código interno
    public string? ManufacturerPartNo { get; set; }       // Ref. fabricante
    public string? Brand { get; set; }
    public string Name { get; set; } = "";                // Descrição curta
    public string? Category { get; set; }                 // Opcional (texto)
    public string? Subcategory { get; set; }              // Opcional (texto)
    public string? Ean { get; set; }

    public decimal? Price { get; set; }                   // sem IVA (normalizado .)
    public int? Stock1 { get; set; }                      // stock local / principal
    public int? Stock2 { get; set; }                      // stock remoto / secundário
    public decimal? WeightKg { get; set; }

    public DateTime ImportedAt { get; set; }              // quando importado
    public string RawJson { get; set; } = "";             // linha original serializada

    public string? CategoryPath { get; set; }      // ex.: "Informática|Periféricos|Ratos"
    public int? SupplierCategoryId { get; set; }
}


public class SupplierCategory
{
    public int SupplierCategoryId { get; set; }
    public int SupplierId { get; set; }
    public int? ParentSupplierCategoryId { get; set; }
    public string Name { get; set; } = null!;
    public string FullPath { get; set; } = null!;
    public DateTime UpdatedAt { get; set; }
}

public class CategoryMapping
{
    public int SupplierId { get; set; }
    public int SupplierCategoryId { get; set; }
    public int EcwidCategoryId { get; set; }
    public string? Notes { get; set; }
    public decimal? Confidence { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class CategoryPathBuilder
{
    public static string? BuildPath(string? category, string? subcategory, string? rawJson)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(category)) parts.Add(category.Trim());
        if (!string.IsNullOrWhiteSpace(subcategory)) parts.Add(subcategory.Trim());
        // (Se um dia precisares de níveis extra do RawJson, adicionamos aqui)
        return parts.Count == 0 ? null : string.Join("|", parts);
    }
}