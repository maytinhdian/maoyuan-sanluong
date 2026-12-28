using System.Windows;
using System.Windows.Threading;
using DisplayBoard.App.Services;
using DisplayBoard.App.ViewModels;
using DisplayBoard.App.Views;
using DisplayBoard.Core.Data;
using DisplayBoard.Core.Display;
using DisplayBoard.Core.Entry;
using DisplayBoard.Core.Excel;
using DisplayBoard.Core.Interfaces;
using DisplayBoard.Core.Processing;
using DisplayBoard.Core.Services;
using DisplayBoard.Core.Update;
using DisplayBoard.Server;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace DisplayBoard.App;

public partial class App : Application
{
    private ServiceProvider? _services;
    private TrayService? _tray;
    private MainWindow? _mainWindow;
    private bool _trayHintShown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigureLogging();
        Log.Information("Khởi động Display Board");

        _services = ConfigureServices();

        // Startup flow: cấu hình → cơ sở dữ liệu → snapshot → theo dõi file nội dung phụ → máy chủ → cửa sổ chính.
        var config = _services.GetRequiredService<IConfigurationService>().Current;
        var snapshots = _services.GetRequiredService<ISnapshotService>();
        var watcher = _services.GetRequiredService<IExcelWatcher>();
        watcher.FileChanged += async (_, _) =>
        {
            try
            {
                await snapshots.ReloadAsync();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Lỗi khi đọc lại file nội dung phụ");
            }
        };
        await snapshots.ReloadAsync();   // mở (hoặc tạo) sanluong.db, thư mục dữ liệu có từ đây
        watcher.Watch(config.WatchedFiles(), config.DebounceMilliseconds);
        // Sao lưu hằng ngày và tự xuất Excel theo giờ đặt trong cài đặt.
        _services.GetRequiredService<DataMaintenance>().Start();

        // Máy chủ LAN cho TV xem qua trình duyệt. Lỗi (vd trùng cổng) chỉ hiện ở tab Mạng LAN, không chặn app.
        var server = _services.GetRequiredService<IBoardServer>();
        await server.ApplyAsync(config);

        var display = _services.GetRequiredService<IDisplayManager>();
        var viewModel = _services.GetRequiredService<MainViewModel>();
        // Đang trình chiếu hoặc đang phát cho TV qua mạng: đóng cửa sổ thì ẩn xuống khay, không tắt.
        _mainWindow = new MainWindow(viewModel) { HideOnClose = () => display.IsRunning || server.IsRunning };
        _mainWindow.HiddenToTray += (_, _) =>
        {
            if (_trayHintShown)
                return;
            _trayHintShown = true;
            _tray?.ShowBalloon(server.IsRunning
                ? "Vẫn đang phát cho các TV qua mạng LAN. Mở lại từ biểu tượng ở khay hệ thống."
                : "Vẫn đang trình chiếu. Mở lại từ biểu tượng ở khay hệ thống.");
        };
        _mainWindow.Closed += (_, _) => Shutdown();

        _tray = new TrayService(
            open: ShowMainWindow,
            start: () => viewModel.StartPresentationCommand.Execute(null),
            stop: () => viewModel.StopPresentationCommand.Execute(null),
            exit: () =>
            {
                display.Stop();
                _mainWindow.HideOnClose = null;
                _mainWindow.Close();
            });
        display.RunningChanged += (_, _) => _tray.SetRunning(display.IsRunning);
        _tray.SetName(viewModel.AppTitle);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.AppTitle))
                _tray.SetName(viewModel.AppTitle);
        };

        // Cập nhật: tự kiểm tra định kỳ, có bản mới thì báo ở khay; bộ cài đã chạy thì tắt app để cài đè.
        var updates = _services.GetRequiredService<UpdateService>();
        updates.UpdateFound += (_, release) => Dispatcher.BeginInvoke(() =>
            _tray?.ShowBalloon($"Có bản mới {release.Version.ToString(3)}. Mở app, vào tab Cập nhật để cài."));
        updates.ExitRequested += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            Log.Information("Tắt app để cài bản cập nhật");
            display.Stop();
            _mainWindow.HideOnClose = null;
            _mainWindow.Close();
        });
        updates.Start();

        _mainWindow.Show();
        viewModel.PreviewCommand.Execute(null);
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null)
            return;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddSerilog(dispose: true));
        services.AddSingleton(TimeProvider.System);

        services.AddSingleton<IConfigurationService>(sp => new ConfigurationService(sp.GetRequiredService<ILogger<ConfigurationService>>()));
        services.AddSingleton<IExcelDataReader, ExcelDataReader>();
        services.AddSingleton<SnapshotBuilder>();
        services.AddSingleton<ProductionDatabase>();
        services.AddSingleton<DataMaintenance>();
        services.AddSingleton<ISnapshotService, SnapshotService>();
        services.AddSingleton<IExcelWatcher, ExcelWatcher>();
        services.AddSingleton<IScreenManager, ScreenManager>();
        services.AddSingleton<IDisplayManager, DisplayManager>();
        // Nhập liệu (/nhap) và trang quản lý (/quan-ly) qua trình duyệt: ghi thẳng vào cơ sở dữ liệu.
        services.AddSingleton<EntryService>();
        // Cập nhật phần mềm từ GitHub Releases (tab Cập nhật trong app và /quan-ly). Sao lưu dữ liệu trước khi cài.
        services.AddSingleton(sp => new UpdateService(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<UpdateService>>(),
            backup: () => sp.GetRequiredService<DataMaintenance>().BackupBeforeUpdate()));
        services.AddSingleton<UpdateViewModel>();
        services.AddSingleton<IBoardServer, BoardServer>();
        foreach (var view in ViewCatalog.CreateDefault())
            services.AddSingleton(view);

        services.AddSingleton<ClockViewModel>();
        services.AddSingleton<DisplayViewFactory>();
        services.AddTransient<DisplayHostViewModel>();
        services.AddSingleton<Func<DisplayHostViewModel>>(sp => () => sp.GetRequiredService<DisplayHostViewModel>());
        services.AddSingleton<MainViewModel>();
        return services.BuildServiceProvider();
    }

    private void ConfigureLogging()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayBoard", "logs");
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(folder, "display-board-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30)
            .CreateLogger();

        // Không để lỗi bất ngờ làm tắt app: ghi log rồi tiếp tục, TV giữ nội dung đang có.
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Lỗi không xử lý trên UI thread");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Lỗi không xử lý (terminating={Terminating})", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Task lỗi không được xử lý");
            args.SetObserved();
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("Tắt Display Board");
        _tray?.Dispose();
        _services?.Dispose();
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
