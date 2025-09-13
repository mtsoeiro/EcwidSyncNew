using System; // DateTime, Environment, Math
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EcwidSync.Infrastructure;
using EcwidSync.Infrastructure.Ef;
using EcwidSync.Infrastructure.Importers;
using EcwidSync.Infrastructure.Stores;
using EcwidSync.Infrastructure.Suppliers;
using EcwidSync.Presentation.Categories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using Wpf.Ui;               // IContentDialogService
using Wpf.Ui.Controls;     // ContentDialog

namespace EcwidSync.Presentation;

public partial class MainViewModel : ObservableObject
{
    private readonly IEcwidClient _ecwid;
    private readonly IContentDialogService _dialogs;
    private readonly CategoryStore _cats;
    private readonly ProductStore _prod;
    private readonly StatsStore _stats;
    private readonly ISupplierImporter _supplierImport;
    private readonly SupplierQueryStore _supplierQuery;
    private readonly IServiceProvider _sp;
    private readonly IWindowManager _windows;

    public int[] PageSizeOptions { get; } = new[] { 50, 100, 200 };
    [ObservableProperty] private bool isBusy;

    [ObservableProperty] private int totalCategories;
    [ObservableProperty] private int totalProducts;
    [ObservableProperty] private int totalLinks;
    [ObservableProperty] private int enabledProducts;
    [ObservableProperty] private int disabledProducts;
    [ObservableProperty] private DateTime? lastProductUpdated;
    [ObservableProperty] private DateTime? lastCategoryUpdated;
    [ObservableProperty] private string lastProductUpdatedDisplay = "—";
    [ObservableProperty] private string lastCategoryUpdatedDisplay = "—";
    [ObservableProperty] private string lastProductsSyncDisplay = "—";
    [ObservableProperty] private string lastCategoriesSyncDisplay = "—";
    [ObservableProperty] private DateTime? lastProductsSyncUtc;
    [ObservableProperty] private DateTime? lastCategoriesSyncUtc;

    // --- Fornecedores (viewer) ---
    public ObservableCollection<SupplierOption> SupplierList { get; } = new();
    public ObservableCollection<SupplierItemRow> SupplierItems { get; } = new();
    [ObservableProperty] private int? selectedSupplierId;
    [ObservableProperty] private string supplierSearch = "";
    [ObservableProperty] private int supplierItemsTotal;
    [ObservableProperty] private int supplierTake = 100;
    [ObservableProperty] private int supplierSkip = 0;

    public MainViewModel(
        IEcwidClient ecwid,
        IContentDialogService dialogs,
        CategoryStore cats,
        ProductStore prod,
        StatsStore stats,
        ISupplierImporter supplierImport,
        SupplierQueryStore supplierQuery,
        IServiceProvider sp,
        IWindowManager windows)
    {
        _ecwid = ecwid;
        _dialogs = dialogs;
        _cats = cats;
        _prod = prod;
        _stats = stats;
        _supplierImport = supplierImport;
        _supplierQuery = supplierQuery;
        _sp = sp;
        _windows = windows;
    }

    partial void OnSelectedSupplierIdChanged(int? value)
    {
        SupplierSkip = 0;
        _ = SupplierRefreshItems(CancellationToken.None);
    }

    partial void OnLastProductUpdatedChanged(DateTime? value)
        => LastProductUpdatedDisplay = value.HasValue ? value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";

    partial void OnLastCategoryUpdatedChanged(DateTime? value)
        => LastCategoryUpdatedDisplay = value.HasValue ? value.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";

    partial void OnLastProductsSyncUtcChanged(DateTime? v)
        => LastProductsSyncDisplay = v.HasValue ? v.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";

    partial void OnLastCategoriesSyncUtcChanged(DateTime? v)
        => LastCategoriesSyncDisplay = v.HasValue ? v.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "—";

    // =====================================================================
    // Helpers comuns (Busy, Dialogs, Export, Preview, Sync, Import)
    // =====================================================================

    private async Task WithBusy(Func<CancellationToken, Task> action, CancellationToken ct, string? userFacingErrorTitle = "Erro")
    {
        try { IsBusy = true; await action(ct); }
        catch (Exception ex)
        {
            await _dialogs.ShowAsync(new ContentDialog
            {
                Title = userFacingErrorTitle ?? "Erro",
                Content = ex.Message,
                CloseButtonText = "Fechar"
            }, ct);
        }
        finally { IsBusy = false; }
    }

    private Task ShowInfoAsync(string title, string content, CancellationToken ct) =>
        _dialogs.ShowAsync(new ContentDialog { Title = title, Content = content, CloseButtonText = "OK" }, ct);

    private static async Task ExportAllAsync(
        string entityName,
        string filePrefix,
        Func<int, int, CancellationToken, Task<(int total, string rawJson)>> getPage,
        CancellationToken ct)
    {
        const int limit = 100;
        var first = await getPage(0, limit, ct);
        var total = first.total;

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "EcwidSync");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{filePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}.json");

        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });

        writer.WriteStartObject();
        writer.WriteString("source", "ecwid");
        writer.WriteString("entity", entityName);
        writer.WriteNumber("total", total);
        writer.WriteString("exportedAt", DateTimeOffset.Now.ToString("O"));
        writer.WritePropertyName("items");
        writer.WriteStartArray();

        static void WriteItems(Utf8JsonWriter w, string raw)
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("items", out var items))
                foreach (var it in items.EnumerateArray()) it.WriteTo(w);
        }

        WriteItems(writer, first.rawJson);

        for (int offset = limit; offset < total; offset += limit)
        {
            var page = await getPage(offset, limit, ct);
            WriteItems(writer, page.rawJson);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        await writer.FlushAsync(ct);
    }

    private async Task PreviewFirstPageAsync(string title, Func<int, int, CancellationToken, Task<(int total, string rawJson)>> getPage, CancellationToken ct)
    {
        const int limit = 100;
        var page = await getPage(0, limit, ct);
        var preview = page.rawJson.Length > 1200 ? page.rawJson[..1200] + "..." : page.rawJson;
        await ShowInfoAsync($"{title} — página 1 de {(page.total + limit - 1) / limit} (total: {page.total})", preview, ct);
    }

    private async Task SyncCategoriesAsync(CancellationToken ct)
    {
        var (up, del) = await _cats.MirrorAllFromApiAsync(_ecwid, ct);
        await _stats.SetLastSyncAsync("CategoriesLastSyncUtc", ct);
        await _cats.RebuildProductCountsAsync(includeChildren: true, onlyEnabledProducts: true, ct);
        await RefreshDashboard(ct);

        await ShowInfoAsync("Categorias guardadas",
            $"Inseridas/atualizadas: {up}\nRemovidas: {del}\nBD: SQL Server (EcwidSync @ .\\SQLEXPRESS)", ct);
    }

    private async Task SyncProductsAsync(CancellationToken ct)
    {
        var (pCount, links) = await _prod.UpsertAllFromApiAsync(_ecwid, ct);
        await _stats.SetLastSyncAsync("ProductsLastSyncUtc", ct);
        await _cats.RebuildProductCountsAsync(includeChildren: true, onlyEnabledProducts: true, ct);
        await RefreshDashboard(ct);

        await ShowInfoAsync("Produtos guardados",
            $"Inseridos/atualizados: {pCount}\nLigações produto–categoria: {links}", ct);
    }

    private async Task ImportSupplierAsync(string title, string filter, string supplierKey, CancellationToken ct)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (dlg.ShowDialog() != true) return;

        int imported;
        await using (var fs = File.OpenRead(dlg.FileName))
            imported = await _supplierImport.ImportAsync(supplierKey, fs, ct);

        // Pós-import: garantir schema + sync das categorias do fornecedor
        await using (var db = await _sp.GetRequiredService<IDbContextFactory<EcwidDbContext>>().CreateDbContextAsync(ct))
        {
            await SupplierEnsureTables.EnsureAsync(db, ct);
            var supplierId = await db.Suppliers.Where(s => s.Key == supplierKey)
                                               .Select(s => s.SupplierId).SingleAsync(ct);
            var sync = _sp.GetRequiredService<ISupplierCategorySyncService>();
            await sync.SyncAfterImportAsync(supplierId, ct);
        }

        await ShowInfoAsync(title, $"Linhas importadas/atualizadas: {imported}", ct);
        await SupplierLoadSuppliers(ct);
    }

    // -------------------------------------------------
    // Ecwid: Testes e Export
    // -------------------------------------------------
    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task TestarLigacao(CancellationToken ct) =>
        WithBusy(async _ =>
        {
            var json = await _ecwid.GetProfileRawAsync(ct);
            var preview = json.Length > 800 ? json[..800] + "..." : json;
            await ShowInfoAsync("Ecwid", preview, ct);
        }, ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task CategoriasPrimeiraPagina(CancellationToken ct) =>
        WithBusy(_ => PreviewFirstPageAsync(
            "Categorias",
            async (o, l, token) =>
            {
                var p = await _ecwid.GetCategoriesPageRawAsync(o, l, token);
                return (p.total, p.rawJson);
            }, ct), ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task ProdutosPrimeiraPagina(CancellationToken ct) =>
        WithBusy(_ => PreviewFirstPageAsync(
            "Produtos",
            async (o, l, token) =>
            {
                var p = await _ecwid.GetProductsPageRawAsync(o, l, token);
                return (p.total, p.rawJson);
            }, ct), ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task CategoriasDescarregarTodas(CancellationToken ct) =>
        WithBusy(_ => ExportAllAsync(
            "categories", "categories_full",
            async (o, l, token) =>
            {
                var p = await _ecwid.GetCategoriesPageRawAsync(o, l, token);
                return (p.total, p.rawJson);
            }, ct), ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task ProdutosDescarregarTodas(CancellationToken ct) =>
        WithBusy(_ => ExportAllAsync(
            "products", "products_full",
            async (o, l, token) =>
            {
                var p = await _ecwid.GetProductsPageRawAsync(o, l, token);
                return (p.total, p.rawJson);
            }, ct), ct);

    // -------------------------------------------------
    // Sincronização BD
    // -------------------------------------------------
    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task CategoriasGuardarBd(CancellationToken ct) =>
        WithBusy(_ => SyncCategoriesAsync(ct), ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task ProdutosGuardarBd(CancellationToken ct) =>
        WithBusy(_ => SyncProductsAsync(ct), ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task SincronizarTudo(CancellationToken ct) =>
        WithBusy(async _ =>
        {
            await SyncCategoriesAsync(ct);
            await SyncProductsAsync(ct);
            await ShowInfoAsync("Sincronização concluída", "Categorias e Produtos sincronizados.", ct);
        }, ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task RefreshDashboard(CancellationToken ct)
    {
        try
        {
            IsBusy = true;
            var s = await _stats.GetAsync(ct);

            TotalCategories = s.Categories;
            TotalProducts = s.Products;
            TotalLinks = s.Links;
            EnabledProducts = s.EnabledProducts;
            DisabledProducts = s.DisabledProducts;
            LastProductUpdated = s.LastProductUpdated;
            LastCategoryUpdated = s.LastCategoryUpdated;
            LastProductsSyncUtc = s.LastProductsSyncUtc;
            LastCategoriesSyncUtc = s.LastCategoriesSyncUtc;
        }
        finally { IsBusy = false; }
    }

    // -------------------------------------------------
    // Fornecedores (import + grelha)
    // -------------------------------------------------
    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task ImportarEet(CancellationToken ct) =>
        WithBusy(_ => ImportSupplierAsync(
            "EET",
            "CSV (*.csv)|*.csv|Todos os ficheiros (*.*)|*.*",
            SupplierKeys.Eet, ct), ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private Task ImportarAlso(CancellationToken ct) =>
        WithBusy(_ => ImportSupplierAsync(
            "Fornecedor TXT",
            "TXT (*.txt)|*.txt|Todos os ficheiros (*.*)|*.*",
            SupplierKeys.Also, ct), ct);

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task SupplierLoadSuppliers(CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            SupplierList.Clear();
            foreach (var s in await _supplierQuery.GetSuppliersAsync(ct))
                SupplierList.Add(s);

            if (SelectedSupplierId is null && SupplierList.Count > 0)
                SelectedSupplierId = SupplierList[0].SupplierId;

            await SupplierRefreshItems(ct);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task SupplierRefreshItems(CancellationToken ct)
    {
        if (SelectedSupplierId is null) return;

        IsBusy = true;
        try
        {
            var (items, total) = await _supplierQuery
                .GetItemsAsync(SelectedSupplierId.Value, SupplierSearch, SupplierTake, SupplierSkip, ct);

            SupplierItems.Clear();
            foreach (var it in items) SupplierItems.Add(it);
            SupplierItemsTotal = total;
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task SupplierPrevPage(CancellationToken ct)
    {
        if (SupplierSkip <= 0) return;
        SupplierSkip = Math.Max(0, SupplierSkip - SupplierTake);
        await SupplierRefreshItems(ct);
    }

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task SupplierNextPage(CancellationToken ct)
    {
        if (SupplierSkip + SupplierTake >= SupplierItemsTotal) return;
        SupplierSkip += SupplierTake;
        await SupplierRefreshItems(ct);
    }

    [RelayCommand]
    private void AbrirCategorias() => _windows.ShowSingleton<CategoriesWindow>();
}
