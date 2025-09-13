using System.Threading;
using System.Threading.Tasks;

namespace EcwidSync.Infrastructure
{
    public interface IEcwidClient
    {
        Task<string> GetProfileRawAsync(CancellationToken ct = default);

        Task<(int total, string rawJson)> GetCategoriesPageRawAsync(int offset, int limit, CancellationToken ct = default);

        Task<(int total, string rawJson)> GetProductsPageRawAsync(int offset, int limit, CancellationToken ct = default);

        Task<int> CreateCategoryAsync(string name, int? parentId, bool enabled, CancellationToken ct = default);
        Task UpdateCategoryAsync(int id, string name, int? parentId, bool enabled, CancellationToken ct = default);
        Task DeleteCategoryAsync(int id, CancellationToken ct = default);
        Task<string> GetCategoryRawByIdAsync(int id, CancellationToken ct = default);
    }
}
