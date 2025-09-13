using EcwidSync.Infrastructure.Ef;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Net.Http.Headers;
using EcwidSync.Infrastructure.Ef;
using EcwidSync.Infrastructure.Stores;

namespace EcwidSync.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        var opt = new EcwidOptions();
        config.GetSection("Ecwid").Bind(opt);

        services.Configure<EcwidOptions>(config.GetSection("Ecwid"));

        services.AddHttpClient<IEcwidClient, EcwidClient>(http =>
        {
            http.BaseAddress = new Uri($"https://app.ecwid.com/api/v3/{opt.StoreId}/");
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.AccessToken);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });

        // SQL Server Express
        var cs = config.GetConnectionString("EcwidDb")
                 ?? "Server=.\\SQLEXPRESS;Database=EcwidSync;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True";

        services.AddDbContextFactory<EcwidDbContext>(o => o.UseSqlServer(cs));
        services.AddScoped<ISupplierCategorySyncService, SupplierCategorySyncService>();
        services.AddSingleton<CategoryStore>();
        services.AddSingleton<ProductStore>();
        services.AddSingleton<StatsStore>();
        services.AddScoped<ISupplierCategorySyncService, SupplierCategorySyncService>();

        return services;
    }
}
