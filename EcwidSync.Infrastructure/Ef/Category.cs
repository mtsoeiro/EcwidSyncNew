public sealed class Category
{
    public int CategoryId { get; set; }

    public int? ParentId { get; set; }

    public string Name { get; set; } = "";

    public bool Enabled { get; set; } = true;      // <-- não-nulo + default

    public int? OrderBy { get; set; }

    public int ProductCount { get; set; } = 0;     // <-- não-nulo + default

    public DateTime? Updated { get; set; }

    public string RawJson { get; set; } = "{}";  // não-nulo
}