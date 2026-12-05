using DisplayBoard.Core.Interfaces;
using DisplayBoard.Core.Models;

namespace DisplayBoard.Core.Display;

/// <summary>Định nghĩa view dùng chung. App chỉ cần đăng ký thêm cặp ViewModel/UserControl theo Id.</summary>
public sealed class ViewDefinition(string id, string name, Func<DisplayDataSnapshot, bool> hasContent) : IDisplayViewDefinition
{
    public string Id => id;
    public string Name => name;
    public bool HasContent(DisplayDataSnapshot snapshot) => hasContent(snapshot);
}

public sealed class DetailViewDefinition : IDisplayViewDefinition
{
    public const int RowsPerPage = 10;
    public static readonly TimeSpan PageDuration = TimeSpan.FromSeconds(8);

    public string Id => ViewIds.Detail;
    public string Name => "Chi tiết sản lượng";
    public bool HasContent(DisplayDataSnapshot snapshot) => snapshot.Products.Count > 0;

    public static int PageCount(DisplayDataSnapshot snapshot) =>
        Math.Max(1, (int)Math.Ceiling(snapshot.Products.Count / (double)RowsPerPage));

    public TimeSpan? GetRequiredDuration(DisplayDataSnapshot snapshot) => PageDuration * PageCount(snapshot);
}

/// <summary>Lưới thẻ sản phẩm: tối đa 9 thẻ/trang, nhiều hơn thì lật trang.</summary>
public sealed class ProductProgressViewDefinition : IDisplayViewDefinition
{
    public const int CardsPerPage = 9;
    public static readonly TimeSpan PageDuration = TimeSpan.FromSeconds(10);

    public string Id => ViewIds.ProductProgress;
    public string Name => "Tiến độ từng chuyền";
    public bool HasContent(DisplayDataSnapshot snapshot) => snapshot.Products.Count > 0;

    public static int PageCount(DisplayDataSnapshot snapshot) =>
        Math.Max(1, (int)Math.Ceiling(snapshot.Products.Count / (double)CardsPerPage));

    public TimeSpan? GetRequiredDuration(DisplayDataSnapshot snapshot) => PageDuration * PageCount(snapshot);
}

/// <summary>
/// Hàng lỗi: lưới ảnh QC chụp, 6 / 4 / 2 ảnh mỗi trang (ít ảnh thì ảnh to hơn), tự lật trang.
/// File chưa có ảnh thì chỉ một trang bảng số lỗi.
/// </summary>
public sealed class DefectsViewDefinition(string id, string name, int photosPerPage) : IDisplayViewDefinition
{
    public static readonly TimeSpan PageDuration = TimeSpan.FromSeconds(10);

    public string Id => id;
    public string Name => name;
    public int PhotosPerPage => photosPerPage;
    public bool HasContent(DisplayDataSnapshot snapshot) => snapshot.HasDefectData;

    public static int PhotosPerPageOf(string viewId) => viewId switch
    {
        ViewIds.Defects2 => 2,
        ViewIds.Defects4 => 4,
        _ => 6
    };

    public static int PageCount(DisplayDataSnapshot snapshot, int photosPerPage) =>
        Math.Max(1, (int)Math.Ceiling(snapshot.DefectPhotos.Count / (double)photosPerPage));

    public TimeSpan? GetRequiredDuration(DisplayDataSnapshot snapshot) => PageDuration * PageCount(snapshot, photosPerPage);
}

/// <summary>
/// Cảnh Video trên màn hình cắm vào máy chủ (bản TV trình duyệt tự tính giống hệt trong board.js).
/// Lượt chiếu thứ n phát video thứ n trong danh sách video hợp lệ hôm nay. Thời gian = độ dài video (cộng chút dự phòng,
/// view báo hết video thì chuyển sớm), hoặc số giây tối đa đã đặt.
/// </summary>
public sealed class VideoViewDefinition(TimeProvider? time = null) : IDisplayViewDefinition
{
    /// <summary>Thêm vào độ dài video phòng khi tải chậm; view báo hết video thì chuyển cảnh ngay.</summary>
    public static readonly TimeSpan EndSlack = TimeSpan.FromSeconds(10);
    /// <summary>Video chưa biết độ dài (trình duyệt không đọc được lúc tải lên): chiếu tối đa chừng này rồi chuyển.</summary>
    public static readonly TimeSpan UnknownLength = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public string Id => ViewIds.Video;
    public string Name => "Video";
    public bool ExactDuration => true;

    public bool HasContent(DisplayDataSnapshot snapshot) => Playable(snapshot, Today()).Count > 0;

    public TimeSpan? GetRequiredDuration(DisplayDataSnapshot snapshot, int round) =>
        Pick(snapshot, Today(), round) is { } video ? PlayTime(video) : null;

    public DateOnly Today() => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    public static IReadOnlyList<TvVideoItem> Playable(DisplayDataSnapshot snapshot, DateOnly today, string screen = TvVideoItem.ServerScreen) =>
        snapshot.TvVideos.Where(v => v.ShowsOn(today, screen)).ToList();

    public static TvVideoItem? Pick(DisplayDataSnapshot snapshot, DateOnly today, int round, string screen = TvVideoItem.ServerScreen)
    {
        var list = Playable(snapshot, today, screen);
        return list.Count == 0 ? null : list[(int)((uint)round % (uint)list.Count)];
    }

    public static TimeSpan PlayTime(TvVideoItem video) =>
        video.MaxSeconds is > 0 ? TimeSpan.FromSeconds(video.MaxSeconds.Value)
        : video.DurationSeconds is > 0 ? TimeSpan.FromSeconds(video.DurationSeconds.Value) + EndSlack
        : UnknownLength;
}

public static class ViewCatalog
{
    public static IReadOnlyList<IDisplayViewDefinition> CreateDefault() =>
    [
        new ViewDefinition(ViewIds.Overview, "Sản lượng hôm nay", _ => true),
        new ViewDefinition(ViewIds.Ranking, "Bảng xếp hạng chuyền", s => s.Products.Count > 0),
        new ProductProgressViewDefinition(),
        new ViewDefinition(ViewIds.TopProducts, "Chuyền dẫn đầu", s => s.Products.Any(p => p.DailyRate is not null)),
        // Tất cả đạt vẫn hiển thị màn hình chúc mừng.
        new ViewDefinition(ViewIds.NotMet, "Chuyền chưa đạt", s => s.Products.Any(p => p.DailyRate is not null)),
        new ViewDefinition(ViewIds.Notice, "Thông báo / Thông điệp", s => s.Notices.Count > 0),
        new DetailViewDefinition(),
        new ViewDefinition(ViewIds.MonthProgress, "Tiến độ tháng", s => s.HasMonthData),
        new ViewDefinition(ViewIds.Lines, "So sánh các chuyền", s => s.HasMultipleLines),
        new ViewDefinition(ViewIds.Hourly, "Sản lượng theo giờ", s => s.HasHourlyData),
        new DefectsViewDefinition(ViewIds.Defects, "Hàng lỗi (6 ảnh/trang)", 6),
        new DefectsViewDefinition(ViewIds.Defects4, "Hàng lỗi (4 ảnh dọc/trang)", 4),
        new DefectsViewDefinition(ViewIds.Defects2, "Hàng lỗi (2 ảnh rất lớn/trang)", 2),
        new VideoViewDefinition(),
    ];
}
