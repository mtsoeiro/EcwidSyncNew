using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EcwidSync.Presentation.Categories;

public partial class CategoryTreeNode : ObservableObject
{
    public int Id { get; }
    public int? ParentId { get; }

    [ObservableProperty] private string name;
    [ObservableProperty] private bool enabled;
    [ObservableProperty] private int productCount;
    [ObservableProperty] private DateTime? updated;

    // Árvore
    public ObservableCollection<CategoryTreeNode> Children { get; } = new();

    // Estado visual
    [ObservableProperty] private bool isExpanded;
    [ObservableProperty] private bool isSelected;

    // --------- PAI (implementado manualmente) ---------
    private CategoryTreeNode? _parent;
    public CategoryTreeNode? Parent
    {
        get => _parent;
        internal set
        {
            if (SetProperty(ref _parent, value))
            {
                OnPropertyChanged(nameof(ParentName));
                OnPropertyChanged(nameof(ParentDisplay));
            }
        }
    }

    public string ParentName => Parent?.Name ?? "—";

    public string ParentDisplay =>
        ParentId.HasValue
            ? $"{ParentId} — {Parent?.Name ?? "(desconhecido)"}"
            : "—";
    // ---------------------------------------------------

    public CategoryTreeNode(int id, int? parentId, string name, bool enabled, int productCount, DateTime? updated)
    {
        Id = id;
        ParentId = parentId;
        this.name = name;
        this.enabled = enabled;
        this.productCount = productCount;
        this.updated = updated;
    }
}
