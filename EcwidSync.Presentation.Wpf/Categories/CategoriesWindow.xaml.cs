using Wpf.Ui.Controls;
using Wpf.Ui;

namespace EcwidSync.Presentation.Categories;

public partial class CategoriesWindow : FluentWindow
{
    public CategoriesWindow(CategoriesViewModel vm, IContentDialogService dialogs)
    {
        InitializeComponent();
        DataContext = vm;

        // aponto o host do ContentDialog para o Grid CatDialogHost
        dialogs.SetDialogHost(CatDialogHost);

        Loaded += async (_, __) =>
        {
            if (DataContext is CategoriesViewModel m)
                await m.LoadCommand.ExecuteAsync(null);
        };
    }
}
