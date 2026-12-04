namespace DisplayBoard.Core.Models;

public enum ProgressStatus
{
    None,
    Met,
    Near,
    Behind
}

/// <summary>Một chuyền (chạy một mã sản phẩm) đã sẵn sàng hiển thị. Số lấy nguyên từ Excel.</summary>
public sealed record ProductDaily
{
    public required string Line { get; init; }
    public required string ProductCode { get; init; }
    public required string DisplayName { get; init; }
    public required string Color { get; init; }
    public string? ImagePath { get; init; }
    public string? ShiftCode { get; init; }
    public decimal? ShiftHours { get; init; }
    public decimal? HourlyTarget { get; init; }
    public decimal DailyTarget { get; init; }
    public decimal DailyActual { get; init; }
    public bool HasActual { get; init; }
    public decimal? DailyVariance { get; init; }
    public decimal? DailyRate { get; init; }
    public ProgressStatus DailyStatus { get; init; }
    public decimal? Remaining { get; init; }
    public decimal? HoursEntered { get; init; }
    public decimal? TargetToNow { get; init; }
    public decimal? HourlyProgress { get; init; }
    public ProgressStatus HourlyStatus { get; init; }
    public decimal? Workers { get; init; }
    public decimal? RunHours { get; init; }
    /// <summary>PPH = thực tế ÷ (số công nhân × số giờ đã chạy).</summary>
    public decimal? Pph { get; init; }
    public decimal? PphTarget { get; init; }
    /// <summary>Trạng thái PPH so với PPH mục tiêu (≥100% đạt, ≥90% gần đạt).</summary>
    public ProgressStatus PphStatus { get; init; }
    public DateOnly? PreviousDay { get; init; }
    public decimal? CarriedShortfall { get; init; }
    public decimal? MonthTarget { get; init; }
    public decimal? MonthCumulative { get; init; }
    public decimal? MonthRate { get; init; }
    public ProgressStatus MonthStatus { get; init; }
    public decimal? MonthRemaining { get; init; }
    public decimal? LineMonthCumulative { get; init; }
    /// <summary>Thiếu tháng trước của mã hàng (V19, chỉ hiển thị, không cộng vào mục tiêu).</summary>
    public decimal? PreviousMonthShortfall { get; init; }
    /// <summary>Ngày làm việc còn lại trong tháng, tính cả ngày đang hiển thị (V19).</summary>
    public decimal? WorkingDaysLeft { get; init; }
    /// <summary>Cần làm mỗi ngày để kịp mục tiêu tháng (V19).</summary>
    public decimal? NeededPerDay { get; init; }
    /// <summary>Số hàng lỗi trong ngày (V19, null = chưa nhập).</summary>
    public decimal? Defects { get; init; }
    /// <summary>Tỷ lệ lỗi % do Excel tính (V19).</summary>
    public decimal? DefectRate { get; init; }
    public ProgressStatus DefectStatus { get; init; }
    public IReadOnlyList<decimal?> Hourly { get; init; } = [];
    public string? StatusText { get; init; }
    public string? Note { get; init; }
    /// <summary>Thứ hạng theo % đạt trong ngày (1 = cao nhất).</summary>
    public int Rank { get; init; }
}

/// <summary>Một ảnh hoặc video hàng lỗi để chiếu (sheet HANG_LOI). ImagePath null = không tìm thấy file.</summary>
public sealed record DefectPhoto
{
    public required string Line { get; init; }
    public required string ProductCode { get; init; }
    public required string Color { get; init; }
    public string? DefectType { get; init; }
    public decimal? Quantity { get; init; }
    public TimeOnly? Time { get; init; }
    public required string ImageFile { get; init; }
    public string? ImagePath { get; init; }
    public string? Note { get; init; }
    /// <summary>Tệp là video (theo đuôi file): TV phát tự động, tắt tiếng, lặp lại.</summary>
    public bool IsVideo => Processing.DefectMedia.IsVideo(ImageFile);
}

/// <summary>
/// Một video để chiếu ở cảnh Video (đã bật, có file). VideoPath null = không tìm thấy file.
/// TV tự lọc theo ngày hiện và theo TV (<see cref="ShowsOn"/>) vì snapshot có thể được tính từ hôm trước.
/// </summary>
public sealed record TvVideoItem
{
    public long Id { get; init; }
    public required string Title { get; init; }
    /// <summary>Các dòng nội dung (mỗi dòng một ý), đã bỏ dòng trống.</summary>
    public IReadOnlyList<string> Lines { get; init; } = [];
    public string? Banner { get; init; }
    public string BannerColor { get; init; } = DefaultBannerColor;
    public bool BannerScroll { get; init; }
    public string? FileName { get; init; }
    public string? VideoPath { get; init; }
    public double? DurationSeconds { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public int? MaxSeconds { get; init; }
    public bool Sound { get; init; }
    /// <summary>Rỗng = mọi TV. Ngược lại: số TV mạng ("1", "2"...) và "hdmi" cho màn hình cắm vào máy chủ.</summary>
    public IReadOnlyList<string> Screens { get; init; } = [];
    public string Layout { get; init; } = "A";

    public const string DefaultBannerColor = "#B91C1C";
    public const string ServerScreen = "hdmi";

    public bool ShowsOn(DateOnly today, string screen) =>
        VideoPath is not null
        && (From is null || today >= From) && (To is null || today <= To)
        && (Screens.Count == 0 || Screens.Contains(screen, StringComparer.OrdinalIgnoreCase));
}

public sealed record Notice(
    string Title,
    string Content,
    string? BackgroundImagePath,
    int Order);

/// <summary>Dòng TỔNG CỘNG của sheet HIEN_THI.</summary>
public sealed record ProductionSummary
{
    public DateOnly Date { get; init; }
    public bool IsToday { get; init; }
    public int ProductCount { get; init; }
    public decimal DailyTarget { get; init; }
    public decimal DailyActual { get; init; }
    public decimal? DailyRate { get; init; }
    public ProgressStatus DailyStatus { get; init; }
    public decimal? DailyVariance { get; init; }
    public decimal? Remaining { get; init; }
    public decimal? TargetToNow { get; init; }
    public decimal? HourlyProgress { get; init; }
    /// <summary>PPH chung = tổng thực tế ÷ tổng (công nhân × giờ đã chạy) của các chuyền có nhập số công nhân.</summary>
    public decimal? Pph { get; init; }
    public decimal? PphTarget { get; init; }
    public ProgressStatus PphStatus { get; init; }
    /// <summary>Tổng số công nhân của các chuyền đã nhập số người.</summary>
    public decimal? Workers { get; init; }
    public DateOnly? CarriedFromDate { get; init; }
    public decimal CarriedShortfall { get; init; }
    public int CarriedProductCount { get; init; }
    public decimal? LineMonthCumulative { get; init; }
    /// <summary>Ngày làm việc còn lại trong tháng (V19), lấy từ chuyền đầu tiên có số.</summary>
    public decimal? WorkingDaysLeft { get; init; }
    /// <summary>Tổng số lỗi và tỷ lệ lỗi chung ở dòng TỔNG CỘNG (V19).</summary>
    public decimal? Defects { get; init; }
    public decimal? DefectRate { get; init; }
    public ProgressStatus DefectStatus { get; init; }
    public int MetCount { get; init; }
    public int NotMetCount { get; init; }

    public static ProductionSummary Empty(DateOnly date, bool isToday) => new() { Date = date, IsToday = isToday };
}

public sealed record DisplayDataSnapshot(
    DateTimeOffset GeneratedAt,
    string SheetName,
    ProductionSummary Summary,
    IReadOnlyList<ProductDaily> Products,
    IReadOnlyList<Notice> Notices,
    IReadOnlyList<Slogan> Slogans,
    string Unit,
    string? CompanyName,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Tên chuyền theo thứ tự trong sheet.</summary>
    public IReadOnlyList<string> Lines => Products.Select(p => p.Line).Distinct().ToList();

    public bool HasMultipleLines => Products.Select(p => p.Line).Distinct().Skip(1).Any();

    public bool HasMonthData => Products.Any(p => p.MonthTarget > 0);

    /// <summary>Ảnh hàng lỗi của ngày đang hiển thị, mới nhất trước (V20).</summary>
    public IReadOnlyList<DefectPhoto> DefectPhotos { get; init; } = [];

    /// <summary>Video của cảnh Video, theo thứ tự phát (chưa lọc theo ngày và TV).</summary>
    public IReadOnlyList<TvVideoItem> TvVideos { get; init; } = [];

    public bool HasDefectData => DefectPhotos.Count > 0 || Products.Any(p => p.Defects is not null);

    public bool HasHourlyData => Products.Any(p => p.Hourly.Any(h => h is not null));

    public static DisplayDataSnapshot Empty(DateTimeOffset now) => new(
        now, "",
        ProductionSummary.Empty(DateOnly.FromDateTime(now.LocalDateTime), true),
        [], [], [], "PCS", null, []);
}
