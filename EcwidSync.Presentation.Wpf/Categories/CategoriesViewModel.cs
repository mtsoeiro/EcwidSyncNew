using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EcwidSync.Infrastructure;                   // IEcwidClient
using EcwidSync.Infrastructure.Models;            // CategoryListItem  <<-- IMPORTANTE
using EcwidSync.Infrastructure.Stores;            // CategoryQueryStore, CategoryStore
using Wpf.Ui;                                     // IContentDialogService
using Wpf.Ui.Controls;                            // ContentDialog, ToggleSwitch, TextBox

namespace EcwidSync.Presentation.Categories;

public sealed partial class CategoriesViewModel : ObservableObject, IDisposable
{
    private readonly IContentDialogService _dialogs;
    private readonly CategoryQueryStore _catQuery;
    private readonly CategoryStore _catStore;   // upsert/sync local
    private readonly IEcwidClient _ecwid;       // CRUD remoto

    public CategoriesViewModel(
        IContentDialogService dialogs,
        CategoryQueryStore catQuery,
        CategoryStore catStore,
        IEcwidClient ecwid)
    {
        _dialogs = dialogs;
        _catQuery = catQuery;
        _catStore = catStore;
        _ecwid = ecwid;

        _ = LoadCommand.ExecuteAsync(null);
    }

    public ObservableCollection<CategoryTreeNode> Roots { get; } = new();

    [ObservableProperty] private CategoryTreeNode? selectedNode;
    [ObservableProperty] private string search = string.Empty;
    [ObservableProperty] private bool onlyEnabled;
    [ObservableProperty] private string status = string.Empty;
    [ObservableProperty] private bool isBusy;

    partial void OnSelectedNodeChanged(CategoryTreeNode? _)
    {
        AddChildCommand?.NotifyCanExecuteChanged();
        EditCommand?.NotifyCanExecuteChanged();
        DeleteCommand?.NotifyCanExecuteChanged();
    }

    // --------- Pesquisa/Filtro com debounce ----------
    private CancellationTokenSource? _searchCts;
    private const int DebounceMs = 250;

    // !! NÃO usar '_' como nome de parâmetro (colide com discard no `_ = ...`)
    partial void OnSearchChanged(string value) => _ = DebouncedReload();
    partial void OnOnlyEnabledChanged(bool value) => _ = DebouncedReload();

    private async Task DebouncedReload()
    {
        _searchCts?.Cancel();
        var cts = _searchCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(DebounceMs, cts.Token);
            await LoadCommand.ExecuteAsync(null);
        }
        catch (TaskCanceledException) { /* ignore */ }
    }

    // --------------- Carregar árvore ---------------
    private CancellationTokenSource? _loadCts;

    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task Load(CancellationToken _)
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        var keepSelectedId = SelectedNode?.Id;

        try
        {
            IsBusy = true;

            // lê da BD
            var rows = await _catQuery.GetAsync(
                string.IsNullOrWhiteSpace(Search) ? null : Search,
                OnlyEnabled, ct);

            ct.ThrowIfCancellationRequested();

            // construir snapshot em memória
            var (newRoots, all) = BuildTreeSnapshot(rows);

            // retirar handlers antigos para não vazar memória
            UnsubscribeAll(Roots);

            // aplicar à UI
            Roots.Clear();
            foreach (var r in newRoots) Roots.Add(r);

            // re-selecionar
            if (keepSelectedId is int id) SelectNode(id);

            Status = $"Categorias: {all.Count}";
        }
        catch (TaskCanceledException) { /* ignore */ }
        finally { IsBusy = false; }
    }

    // Usa o tipo correto vindo do QueryStore
    private (List<CategoryTreeNode> roots, Dictionary<int, CategoryTreeNode> map)
        BuildTreeSnapshot(IEnumerable<CategoryListItem> rows)
    {
        var map = new Dictionary<int, CategoryTreeNode>();

        foreach (var r in rows)
        {
            var n = new CategoryTreeNode(r.Id, r.ParentId, r.Name, r.Enabled, r.ProductCount, r.Updated);
            n.PropertyChanged += Node_PropertyChanged;     // << ligar handler real
            map[r.Id] = n;
        }

        var roots = new List<CategoryTreeNode>();
        foreach (var n in map.Values)
        {
            if (n.ParentId.HasValue && map.TryGetValue(n.ParentId.Value, out var p))
            {
                n.Parent = p;
                p.Children.Add(n);
            }
            else roots.Add(n);
        }

        SortRec(roots);
        return (roots, map);
    }

    private static void SortRec(IList<CategoryTreeNode> list)
    {
        var ordered = list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        list.Clear();
        foreach (var x in ordered)
        {
            list.Add(x);
            if (x.Children.Count > 0) SortRec(x.Children);
        }
    }

    private void UnsubscribeAll(IEnumerable<CategoryTreeNode> nodes)
    {
        foreach (var n in nodes)
        {
            n.PropertyChanged -= Node_PropertyChanged;
            if (n.Children.Count > 0) UnsubscribeAll(n.Children);
        }
    }

    private void Node_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CategoryTreeNode.IsSelected) &&
            sender is CategoryTreeNode n && n.IsSelected)
        {
            SelectedNode = n;
        }
    }

    [RelayCommand]
    private Task Refresh(CancellationToken ct) => Load(ct);

    // ---------------------------- CRUD ----------------------------

    private bool CanAddChild() => SelectedNode is not null;
    private bool CanEdit() => SelectedNode is not null;
    private bool CanDelete() => SelectedNode is not null;

    [RelayCommand]
    private async Task AddNew(CancellationToken ct)
    {
        var (ok, name, enabled) = await ShowEditDialogAsync("Nova categoria", string.Empty, true, ct);
        if (!ok || string.IsNullOrWhiteSpace(name)) return;

        var newId = await _ecwid.CreateCategoryAsync(name.Trim(), parentId: null, enabled, ct);
        await _catStore.UpsertFromApiByIdAsync(_ecwid, newId, ct);

        await Load(ct);
        SelectNode(newId);
    }

    [RelayCommand(CanExecute = nameof(CanAddChild))]
    private async Task AddChild(CancellationToken ct)
    {
        if (SelectedNode is null) return;

        var (ok, name, enabled) = await ShowEditDialogAsync("Nova subcategoria", string.Empty, true, ct);
        if (!ok || string.IsNullOrWhiteSpace(name)) return;

        var newId = await _ecwid.CreateCategoryAsync(name.Trim(), SelectedNode.Id, enabled, ct);
        await _catStore.UpsertFromApiByIdAsync(_ecwid, newId, ct);

        await Load(ct);
        SelectNode(newId);
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task Edit(CancellationToken ct)
    {
        if (SelectedNode is null) return;

        var (ok, name, enabled) = await ShowEditDialogAsync(
            "Editar categoria", SelectedNode.Name, SelectedNode.Enabled, ct);

        if (!ok || string.IsNullOrWhiteSpace(name)) return;

        await _ecwid.UpdateCategoryAsync(SelectedNode.Id, name.Trim(), SelectedNode.ParentId, enabled, ct);
        await _catStore.UpsertFromApiByIdAsync(_ecwid, SelectedNode.Id, ct);

        await Load(ct);
        SelectNode(SelectedNode.Id);
    }

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task Delete(CancellationToken ct)
    {
        if (SelectedNode is null) return;

        var confirmed = await ConfirmAsync(
            "Apagar categoria",
            $"Tem a certeza que pretende apagar “{SelectedNode.Name}”?",
            "Apagar", ct);
        if (!confirmed) return;

        try
        {
            await _ecwid.DeleteCategoryAsync(SelectedNode.Id, ct);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowAsync(new ContentDialog
            {
                Title = "Falha ao apagar no Ecwid",
                Content = ex.Message,
                CloseButtonText = "OK"
            }, ct);
            return;
        }

        await _catStore.DeleteLocalAsync(SelectedNode.Id, ct);
        await Load(ct);
    }

    // ------------- Sync remoto → BD → UI -------------
    [RelayCommand(AllowConcurrentExecutions = false)]
    private async Task SyncFromEcwid(CancellationToken ct)
    {
        try
        {
            IsBusy = true;

            var (upserts, deleted) = await _catStore.MirrorAllFromApiAsync(_ecwid, ct);
            await _catStore.RebuildProductCountsAsync(includeChildren: true, onlyEnabledProducts: true, ct);

            await Load(ct);

            await _dialogs.ShowAsync(new ContentDialog
            {
                Title = "Categorias",
                Content = $"Sincronização concluída.\nInseridas/atualizadas: {upserts}\nRemovidas: {deleted}",
                CloseButtonText = "OK"
            }, ct);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowAsync(new ContentDialog
            {
                Title = "Erro ao sincronizar",
                Content = ex.Message,
                CloseButtonText = "Fechar"
            }, ct);
        }
        finally { IsBusy = false; }
    }

    // --------------------------- Helpers UI ---------------------------

    private void SelectNode(int id)
    {
        var node = FindNode(Roots, id);
        if (node is null) return;

        // abrir caminho até ao nó
        for (var p = node.Parent; p is not null; p = p.Parent) p.IsExpanded = true;

        node.IsSelected = true;
    }

    private static CategoryTreeNode? FindNode(IEnumerable<CategoryTreeNode> list, int id)
    {
        foreach (var n in list)
        {
            if (n.Id == id) return n;
            var found = FindNode(n.Children, id);
            if (found is not null) return found;
        }
        return null;
    }

    private async Task<(bool ok, string name, bool enabled)> ShowEditDialogAsync(
        string title, string name, bool enabled = true, CancellationToken ct = default)
    {
        var nameBox = new TextBox
        {
            Text = name,
            Width = 380,
            Margin = new Thickness(0, 8, 0, 8),
            PlaceholderText = "Nome da categoria"
        };

        var enabledSwitch = new ToggleSwitch
        {
            Content = "Ativa",
            IsChecked = enabled,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var panel = new System.Windows.Controls.StackPanel();
        panel.Children.Add(nameBox);
        panel.Children.Add(enabledSwitch);

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = "Guardar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await _dialogs.ShowAsync(dialog, ct);
        var ok = result == ContentDialogResult.Primary;
        return (ok, nameBox.Text, enabledSwitch.IsChecked == true);
    }

    private async Task<bool> ConfirmAsync(string title, string message, string primary, CancellationToken ct)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = primary,
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await _dialogs.ShowAsync(dialog, ct);
        return result == ContentDialogResult.Primary;
    }

    [RelayCommand]
    private void ExpandAll() => VisitRec(Roots, n => n.IsExpanded = true);

    [RelayCommand]
    private void CollapseAll() => VisitRec(Roots, n => { n.IsExpanded = false; n.IsSelected = false; });

    private static void VisitRec(IEnumerable<CategoryTreeNode> nodes, Action<CategoryTreeNode> action)
    {
        foreach (var n in nodes)
        {
            action(n);
            if (n.Children is { Count: > 0 }) VisitRec(n.Children, action);
        }
    }

    public void Dispose()
    {
        try
        {
            _searchCts?.Cancel();
            _loadCts?.Cancel();
            UnsubscribeAll(Roots);
        }
        catch { /* ignore */ }
    }
}
