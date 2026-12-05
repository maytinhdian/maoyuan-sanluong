using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DisplayBoard.App.ViewModels;
using DisplayBoard.Core.Display;
using DisplayBoard.Core.Excel;
using DisplayBoard.Core.Models;
using DisplayBoard.Core.Processing;

namespace DisplayBoard.App.Tests;

/// <summary>
/// Dựng từng view với dữ liệu của file Excel mẫu, render ra PNG và bắt lỗi binding.
/// Chỉ chạy được trên Windows (CI: windows-latest). Ảnh lưu ở TestResults/screenshots.
/// </summary>
public class RenderViewsTests
{
    public static TheoryData<string> ViewIdsData() =>
    [
        ViewIds.Overview, ViewIds.Ranking, ViewIds.ProductProgress, ViewIds.TopProducts,
        ViewIds.NotMet, ViewIds.Notice, ViewIds.Detail, ViewIds.MonthProgress, ViewIds.Lines, ViewIds.Hourly,
        ViewIds.Defects, ViewIds.Defects4, ViewIds.Defects2, ViewIds.Video, ViewIds.Video + ":B"
    ];

    [Theory]
    [MemberData(nameof(ViewIdsData))]
    public void View_renders_without_binding_errors(string viewId)
    {
        var errors = RunSta(() =>
        {
            EnsureApplication();
            var listener = new BindingErrorListener();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            try
            {
                // Hàng lỗi cần sheet HANG_LOI và ảnh mẫu của file V20.
                var snapshot = LoadSampleSnapshot(viewId.StartsWith(ViewIds.Defects, StringComparison.Ordinal) ? "Theo_doi_san_luong_V20_mau.xlsx" : "Theo_doi_san_luong_V18_mau.xlsx");
                // Cảnh Video: "video" = bố cục A, "video:B" = bố cục B (chỉ kiểm tra khung chữ, file không cần phát được).
                var layout = viewId.Split(':').ElementAtOrDefault(1) ?? "A";
                viewId = viewId.Split(':')[0];
                if (viewId == ViewIds.Video)
                    snapshot = snapshot with
                    {
                        TvVideos =
                        [
                            new TvVideoItem
                            {
                                Id = 1, Title = "An toàn lao động – Phòng cháy chữa cháy", Layout = layout,
                                Lines = ["Không để vải vụn gần ổ điện", "Biết vị trí bình chữa cháy gần chuyền", "Khi có chuông: tắt máy, đi theo lối thoát hiểm"],
                                Banner = "Diễn tập PCCC lúc 15:30 thứ Bảy – tất cả công nhân tham gia", BannerScroll = layout == "B",
                                VideoPath = Path.Combine(RepoRoot(), "samples", "display-content.xlsx"), DurationSeconds = 30,
                            },
                        ],
                    };
                var viewModel = new DisplayViewFactory(new ClockViewModel()).Create(viewId);
                viewModel.Update(snapshot);
                viewModel.OnActivated();

                var host = new ContentControl { Content = viewModel, Width = 1920, Height = 1080 };
                host.Measure(new Size(1920, 1080));
                host.Arrange(new Rect(0, 0, 1920, 1080));
                host.UpdateLayout();

                var bitmap = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                Save(bitmap, viewId + (layout == "A" ? "" : "-" + layout));
                viewModel.OnDeactivated();
            }
            finally
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            }
            return listener.Errors;
        });

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    private static DisplayDataSnapshot LoadSampleSnapshot(string file)
    {
        var samples = Path.Combine(RepoRoot(), "samples");
        DisplaySheet sheet;
        using (var stream = File.OpenRead(Path.Combine(samples, file)))
            sheet = DisplaySheetReader.Read(stream);
        ContentData content;
        using (var stream = File.OpenRead(Path.Combine(samples, "display-content.xlsx")))
            content = ContentWorkbookReader.Read(stream);
        var date = sheet.Date ?? DateOnly.FromDateTime(DateTime.Today);
        var now = new DateTimeOffset(date.ToDateTime(new TimeOnly(14, 30)));
        return new SnapshotBuilder().Build(sheet, content, now, Path.Combine(samples, "images"));
    }

    private static void Save(BitmapSource bitmap, string name)
    {
        var folder = Path.Combine(RepoRoot(), "TestResults", "screenshots");
        Directory.CreateDirectory(folder);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, $"{name}.png"));
        encoder.Save(file);
    }

    private static readonly object AppLock = new();

    private static void EnsureApplication()
    {
        lock (AppLock)
        {
            if (Application.Current is not null)
                return;
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
        }
    }

    // Một Application chỉ gắn với một Dispatcher, nên mọi test dùng chung một STA thread.
    private static readonly Lazy<(Thread Thread, System.Windows.Threading.Dispatcher Dispatcher)> Sta = new(() =>
    {
        System.Windows.Threading.Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return (thread, dispatcher!);
    });

    private static T RunSta<T>(Func<T> action) => Sta.Value.Dispatcher.Invoke(action);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DisplayBoard.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Không tìm thấy thư mục gốc repo");
    }

    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message is not null)
                Errors.Add(message);
        }
    }
}
