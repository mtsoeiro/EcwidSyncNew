namespace EcwidSync.Infrastructure.Ef;

public sealed class Product
{
    public int ProductId { get; set; }             // id (Ecwid) — não identity
    public string? Sku { get; set; }
    public string Name { get; set; } = "";
    public decimal Price { get; set; }
    public decimal? CompareToPrice { get; set; }
    public bool Enabled { get; set; }
    public bool TrackInventory { get; set; }
    public int? Quantity { get; set; }
    public DateTime? Updated { get; set; }
    public string RawJson { get; set; } = "";      // tudo o resto
}

public sealed class ProductCategory
{
    public int ProductId { get; set; }
    public int CategoryId { get; set; }
}
