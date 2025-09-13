using Wpf.Ui;
using Wpf.Ui.Controls;
using EcwidSync.Infrastructure;

namespace EcwidSync.Presentation
{
    public partial class MainWindow : FluentWindow
    {
        private readonly IEcwidClient _ecwid;
        private readonly IContentDialogService _dialogs;

        public MainWindow(MainViewModel vm, IEcwidClient ecwid,  IContentDialogService dialogs)
        {
            InitializeComponent();
            _ecwid = ecwid;
            _dialogs = dialogs;
            DataContext = vm;
           
            Loaded += async (_, __) =>
            {
                if (DataContext is MainViewModel mvm)
                    await mvm.RefreshDashboardCommand.ExecuteAsync(null);
            };

            Loaded += async (_, __) =>
            {
                if (DataContext is MainViewModel vm)
                    await vm.SupplierLoadSuppliersCommand.ExecuteAsync(null);
            };
            // v4.0.3: ligar o host (ContentPresenter) ao serviço
            _dialogs.SetDialogHost(RootDialogHost);
        }

        private async void BtnTestarLigacao_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            try
            {
                var json = await _ecwid.GetProfileRawAsync();
                var preview = json.Length > 800 ? json[..800] + "..." : json;

                await _dialogs.ShowAsync(new ContentDialog
                {
                    Title = "Ecwid",
                    Content = preview,
                    CloseButtonText = "OK"
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                await _dialogs.ShowAsync(new ContentDialog
                {
                    Title = "Falha na ligação",
                    Content = ex.Message,
                    CloseButtonText = "Fechar"
                }, CancellationToken.None);
            }
        }

    }
}
