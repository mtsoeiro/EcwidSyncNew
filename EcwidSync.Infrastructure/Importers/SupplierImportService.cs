using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using EcwidSync.Infrastructure.Ef;
using EcwidSync.Infrastructure.Stores;

namespace EcwidSync.Infrastructure.Importers;

public sealed class SupplierImportService : ISupplierImporter
{
    private readonly IDbContextFactory<EcwidDbContext> _factory;
    public SupplierImportService(IDbContextFactory<EcwidDbContext> factory) => _factory = factory;

    public async Task<int> ImportAsync(string supplierKey, Stream file, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await SupplierEnsureTables.EnsureAsync(db, ct);

        var supplier = await db.Suppliers.FirstOrDefaultAsync(x => x.Key == supplierKey, ct);
        if (supplier == null)
        {
            supplier = new Supplier { Key = supplierKey, Name = supplierKey };
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync(ct);
        }

        // Escolha do parser pelo tipo
        // Heurística simples: se file começar com aspas e ; -> CSV EET; senão TXT tab.
        file.Seek(0, SeekOrigin.Begin);
        using var peek = new StreamReader(file, Encoding.Latin1, true, 1024, leaveOpen: true);
        var firstBytes = await peek.ReadLineAsync();
        file.Seek(0, SeekOrigin.Begin);

        if (!string.IsNullOrEmpty(firstBytes) && firstBytes.Contains(';') && firstBytes.Contains("\""))
            return await ImportEetCsv(db, supplier.SupplierId, file, ct);
        else
            return await ImportTxtTab(db, supplier.SupplierId, file, ct);
    }

    // ---------------- EET.CSV (;) decimal vírgula ----------------
    private static async Task<int> ImportEetCsv(EcwidDbContext db, int supplierId, Stream file, CancellationToken ct)
    {
        int count = 0;
        var csv = new StreamReader(file, Encoding.GetEncoding("ISO-8859-1"), detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var delim = ';';
        var headers = (await csv.ReadLineAsync())?.Split(delim) ?? Array.Empty<string>();

        int ColIndex(string name)
        {
            var i = Array.FindIndex(headers, h => string.Equals(h.Trim('"'), name, StringComparison.OrdinalIgnoreCase));
            return i < 0 ? -1 : i;
        }

        var ci = new CultureInfo("pt-PT"); // vírgula → decimal
        int idxItem = ColIndex("Item No.");
        int idxMpn = ColIndex("Manufacturer Part No");
        int idxBrand = ColIndex("Brand Name");
        int idxName = ColIndex("Description");
        int idxPrice = ColIndex("Customers Price");
        int idxStock = ColIndex("Home stock");
        int idxRmt = ColIndex("Remote stock");
        int idxEan = ColIndex("EAN/UPC");
        int idxGwt = ColIndex("Gross Weight (Package, kg)");
        int idxNwt = ColIndex("Net Weight (Product, kg)");
        int idxCat = ColIndex("Web Category Name");

        string? Read(string[] cells, int i) => i >= 0 && i < cells.Length ? TrimQuotes(cells[i]) : null;

        string? SanEan(string? s) => string.IsNullOrWhiteSpace(s) ? null : new string(s.Where(char.IsDigit).ToArray());

        decimal? ParseDec(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (decimal.TryParse(s, NumberStyles.Any, ci, out var d)) return d;
            // fallback: trocar vírgula por ponto
            s = s.Replace(',', '.');
            return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out d) ? d : null;
        }

        int? ParseInt(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Replace('.', ','); // por via das dúvidas
            if (int.TryParse(s, NumberStyles.Integer, ci, out var v)) return v;
            s = s.Replace(",", "");
            return int.TryParse(s, out v) ? v : null;
        }

        string? line;
        while ((line = await csv.ReadLineAsync()) is not null)
        {
            var cells = SplitCsvLine(line, delim);
            var code = Read(cells, idxItem) ?? "";
            if (string.IsNullOrWhiteSpace(code)) continue;

            var item = await db.SupplierItems
                .FirstOrDefaultAsync(x => x.SupplierId == supplierId && x.SupplierCode == code, ct)
                ?? new SupplierItem { SupplierId = supplierId, SupplierCode = code };

            item.ManufacturerPartNo = Read(cells, idxMpn);
            item.Brand = Read(cells, idxBrand);
            item.Name = Read(cells, idxName) ?? "";
            item.Category = Read(cells, idxCat);
            item.Ean = SanEan(Read(cells, idxEan));
            item.Price = ParseDec(Read(cells, idxPrice));
            item.Stock1 = ParseInt(Read(cells, idxStock)) ?? 0;
            item.Stock2 = ParseInt(Read(cells, idxRmt)) ?? 0;

            var gw = ParseDec(Read(cells, idxGwt));
            var nw = ParseDec(Read(cells, idxNwt));
            item.WeightKg = nw ?? gw;

            item.ImportedAt = DateTime.UtcNow;
            item.RawJson = JsonSerializer.Serialize(cells);

            if (db.Entry(item).State == EntityState.Detached) db.SupplierItems.Add(item);

            count++;
            if (count % 1000 == 0) await db.SaveChangesAsync(ct);
        }

        await db.SaveChangesAsync(ct);
        return count;
    }

    private static string TrimQuotes(string s)
        => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    private static string[] SplitCsvLine(string line, char sep)
    {
        // simples: respeita aspas
        var list = new System.Collections.Generic.List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') { quoted = !quoted; continue; }
            if (c == sep && !quoted) { list.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(c);
        }
        list.Add(sb.ToString());
        return list.ToArray();
    }

    // ---------------- TXT TAB (16 colunas) ----------------
    private static async Task<int> ImportTxtTab(EcwidDbContext db, int supplierId, Stream file, CancellationToken ct)
    {
        int count = 0;
        using var sr = new StreamReader(file, Encoding.UTF8, true, leaveOpen: true);
        string? line;
        while ((line = await sr.ReadLineAsync()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var c = line.Split('\t');
            if (c.Length < 8) continue; // precisa de pelo menos preço

            // Mapa conhecido:
            // 0=código fornecedor, 1=EAN, 2=depart., 3=categoria, 4=subcategoria,
            // 5=descrição, 6=stock, 7=preço, 8=MPN, 9=marca, 10=peso kg
            string code = c[0].Trim();
            if (string.IsNullOrWhiteSpace(code)) continue;

            var item = await db.SupplierItems
                .FirstOrDefaultAsync(x => x.SupplierId == supplierId && x.SupplierCode == code, ct)
                ?? new SupplierItem { SupplierId = supplierId, SupplierCode = code };

            item.Ean = SanitizeDigits(c.ElementAtOrDefault(1));
            item.Category = c.ElementAtOrDefault(2);
            item.Subcategory = c.ElementAtOrDefault(3);
            item.Name = c.ElementAtOrDefault(5) ?? "";
            item.Stock1 = ParseInt(c.ElementAtOrDefault(6)) ?? 0;
            item.Price = ParseDotDecimal(c.ElementAtOrDefault(7));
            item.ManufacturerPartNo = c.ElementAtOrDefault(8);
            item.Brand = c.ElementAtOrDefault(9);
            item.WeightKg = ParseDotDecimal(c.ElementAtOrDefault(10));

            item.ImportedAt = DateTime.UtcNow;
            item.RawJson = JsonSerializer.Serialize(c);

            if (db.Entry(item).State == EntityState.Detached) db.SupplierItems.Add(item);

            count++;
            if (count % 2000 == 0) await db.SaveChangesAsync(ct);
        }
        await db.SaveChangesAsync(ct);
        return count;

        static string? SanitizeDigits(string? s)
            => string.IsNullOrWhiteSpace(s) ? null : new string(s.Where(char.IsDigit).ToArray());

        static decimal? ParseDotDecimal(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (decimal.TryParse(s.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
                return d;
            return null;
        }
        static int? ParseInt(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
        }
    }
}
