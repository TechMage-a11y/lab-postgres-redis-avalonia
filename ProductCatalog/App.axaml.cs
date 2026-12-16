using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

using Npgsql;

using ProductCatalog.Services;
using ProductCatalog.ViewModels;
using ProductCatalog.Views;

namespace ProductCatalog;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            const string pgConnection =
                "Host=localhost;Port=5432;Database=labdb;Username=labuser;Password=labpassword";
            const string redisConnection = "localhost:6379,abortConnect=false";

            var dataSource = new NpgsqlDataSourceBuilder(pgConnection).Build();
            var cache = new RedisCacheService(redisConnection);
            var repository = new ProductRepository(dataSource);
            var service = new ProductService(repository, cache);

            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(service)
            };

            desktop.ShutdownRequested += (_, _) =>
            {
                cache.Dispose();
                dataSource.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
