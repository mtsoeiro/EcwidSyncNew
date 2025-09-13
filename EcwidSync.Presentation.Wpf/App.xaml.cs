using System.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using EcwidSync.Infrastructure;
using Wpf.Ui; // <- serviços WPF-UI
using EcwidSync.Infrastructure.Importers;
using EcwidSync.Infrastructure.Stores;
using EcwidSync.Presentation;
using EcwidSync.Presentation.Categories;

namespace EcwidSync.Presentation
{
    public partial class App : Application
    {
        private IHost _host = null!;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _host = Host.CreateDefaultBuilder()
                .ConfigureAppConfiguration((ctx, cfg) =>
                {
                    cfg.AddJsonFile("appsettings.json", optional: true, reloadOnChange: true);
                    cfg.AddUserSecrets<App>(optional: true);
                    cfg.AddEnvironmentVariables();
                })
                .ConfigureServices((ctx, services) =>
                {
                    services.AddInfrastructure(ctx.Configuration);
                    services.AddScoped<ISupplierImporter, SupplierImportService>();
                    // Serviços WPF-UI (v4)
                    services.AddSingleton<IContentDialogService, ContentDialogService>();
                    services.AddScoped<SupplierQueryStore>();
                    services.AddScoped<ISupplierImporter, SupplierImportService>();

                    services.AddSingleton<MainViewModel>();
                    services.AddSingleton<MainWindow>();
                    services.AddSingleton<IWindowManager, WindowManager>();
                    services.AddTransient<CategoriesWindow>();
                    services.AddTransient<CategoriesViewModel>();
                    services.AddTransient<Categories.CategoriesWindow>();
                    services.AddScoped<CategoryQueryStore>();
                    services.AddScoped<ISupplierCategorySyncService, SupplierCategorySyncService>();

                })
                .Build();

            _host.Start();
            var main = _host.Services.GetRequiredService<MainWindow>();
            main.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _host?.Dispose();
            base.OnExit(e);
        }
    }
}
