using System.Windows;
using DBI.VisionKit.Core;
using DBI.VisionKit.Core.Interfaces;
using DBI.VisionKit.Tools.Barcode;
using DBI.VisionKit.Tools.Blob;
using DBI.VisionKit.Tools.Caliper;
using DBI.VisionKit.Tools.Ocr;
using DBI.VisionKit.Tools.Pattern;
using DBI.VisionKit.UI.ViewModels;
using DBI.VisionKit.UI.Views;
using Microsoft.Extensions.DependencyInjection;

namespace DBI.VisionKit.UI;

/// <summary>
/// Application entry point with DI container setup
/// </summary>
public partial class App : Application
{
    public static IServiceProvider ServiceProvider { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var services = new ServiceCollection();
        ConfigureServices(services);
        ServiceProvider = services.BuildServiceProvider();

        if (e.Args is [string file] && file.EndsWith(".workspace.json", StringComparison.OrdinalIgnoreCase))
            OpenOnStartup(file, preview:false);
        else if (e.Args is ["--preview", string path] && path.EndsWith(".workspace.json", StringComparison.OrdinalIgnoreCase))
            OpenOnStartup(path, preview:true);
    }

    private void OpenOnStartup(string path, bool preview) =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(async () =>
        {
            if (MainWindow is not Views.MainWindow home) return;
            home.IsEnabled = false;
            MainWindow? opened;
            try
            {
                opened = await home.OpenWorkspaceFile(path);
            }
            finally { home.IsEnabled = true; }
            if (opened == null) return;
            MainWindow = opened;
            home.Close();
            if (preview) await opened.PreviewLocalInspection();
        }));

    private void ConfigureServices(IServiceCollection services)
    {
        // Register VisionParameters as singleton (shared state for tuning)
        services.AddSingleton(new VisionParameters { Language = "vie+eng", EnhanceText = true });

        // Register Vision Tools
        services.AddSingleton<IVisionTool, BlobTool>();
        services.AddSingleton<BlobTool>();
        services.AddSingleton<OcrTool>();
        services.AddSingleton<BarcodeTool>();
        services.AddSingleton<PatternMatchTool>();
        services.AddSingleton<CaliperTool>();

        // Register all tools as a collection for dynamic tool switching
        services.AddSingleton<IEnumerable<IVisionTool>>(sp => new IVisionTool[]
        {
            sp.GetRequiredService<BlobTool>(),
            sp.GetRequiredService<OcrTool>(),
            sp.GetRequiredService<BarcodeTool>(),
            sp.GetRequiredService<PatternMatchTool>(),
            sp.GetRequiredService<CaliperTool>()
        });

        // Register ViewModels
        services.AddTransient<MainViewModel>();

        // Register Views
        services.AddTransient<Views.MainWindow>();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        GigECapture.CloseUsbCaptures();
        if (ServiceProvider is IDisposable disposable)
        {
            disposable.Dispose();
        }
        base.OnExit(e);
    }
}
