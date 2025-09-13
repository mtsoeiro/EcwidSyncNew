using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace EcwidSync.Infrastructure.Importers;

public interface ISupplierImporter
{
    /// <summary>Importa um ficheiro para staging. Retorna nº de linhas importadas/atualizadas.</summary>
    Task<int> ImportAsync(string supplierKey, Stream file, CancellationToken ct = default);
}
