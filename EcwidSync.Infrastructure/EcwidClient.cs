using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EcwidSync.Infrastructure;

internal sealed class EcwidClient : IEcwidClient
{
    private readonly HttpClient _http;
    public EcwidClient(HttpClient http) => _http = http;

    public async Task<string> GetProfileRawAsync(CancellationToken ct = default)
    {
        using var res = await _http.GetAsync("profile", ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsStringAsync(ct);
    }

    public async Task<(int total, string rawJson)> GetCategoriesPageRawAsync(int offset, int limit, CancellationToken ct = default)
    {
        var url = $"categories?offset={offset}&limit={limit}"; // sem withFields → traz tudo
        using var res = await _http.GetAsync(url, ct);
        res.EnsureSuccessStatusCode();
        var raw = await res.Content.ReadAsStringAsync(ct);

        using var doc = JsonDocument.Parse(raw);
        var total = doc.RootElement.TryGetProperty("total", out var t) ? t.GetInt32() : 0;

        return (total, raw);
    }

    public async Task<(int total, string rawJson)> GetProductsPageRawAsync(int offset, int limit, CancellationToken ct = default)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        limit = Math.Clamp(limit, 1, 100);

        using var res = await _http.GetAsync($"products?offset={offset}&limit={limit}", ct);
        var raw = await res.Content.ReadAsStringAsync(ct);
        res.EnsureSuccessStatusCode();

        int total = 0;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("total", out var t)) total = t.GetInt32();
        }
        catch (JsonException) { /* deixa total=0 */ }

        return (total, raw);
    }

    public async Task<int> CreateCategoryAsync(string name, int? parentId, bool enabled, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new { name, parentId, enabled });
        using var res = await _http.PostAsync("categories",
            new StringContent(payload, Encoding.UTF8, "application/json"), ct);
        res.EnsureSuccessStatusCode();

        var json = await res.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("id").GetInt32();
    }

    public async Task UpdateCategoryAsync(int id, string name, int? parentId, bool enabled, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new { name, parentId, enabled });
        using var res = await _http.PutAsync($"categories/{id}",
            new StringContent(payload, Encoding.UTF8, "application/json"), ct);
        res.EnsureSuccessStatusCode();
    }

    public async Task DeleteCategoryAsync(int id, CancellationToken ct = default)
    {
        using var res = await _http.DeleteAsync($"categories/{id}", ct);
        res.EnsureSuccessStatusCode();
    }

    public async Task<string> GetCategoryRawByIdAsync(int id, CancellationToken ct = default)
    {
        using var res = await _http.GetAsync($"categories/{id}", ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsStringAsync(ct);
    }

}
