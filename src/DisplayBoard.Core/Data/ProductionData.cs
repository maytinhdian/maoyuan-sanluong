namespace DisplayBoard.Core.Data;

/// <summary>Một ca làm việc (CAU_HINH_CA): tối đa 3 đợt làm, giờ ca = tổng thời gian các đợt.</summary>
public sealed record ShiftDef(string Code, string? Name, IReadOnlyList<WorkPeriod> Periods, bool Active = true)
{
    /// <summary>TỔNG GIỜ, làm tròn 2 số lẻ như công thức Excel.</summary>
    public decimal Hours => Math.Round((decimal)Periods.Sum(p => (p.End - p.Start).TotalHours), 2, MidpointRounding.AwayFromZero);

    /// <summary>Các khung giờ GIỜ 1, GIỜ 2... của ca: mỗi đợt chia thành từng giờ, giờ cuối của đợt có thể ngắn hơn 60 phút.</summary>
    public IReadOnlyList<Entry.HourSlot> Slots()
    {
        var slots = new List<Entry.HourSlot>();
        foreach (var (start, end) in Periods.Where(p => p.End > p.Start).Select(p => (p.Start, p.End)))
        {
            for (var s = start; s < end && slots.Count < DayEntry.MaxHours;)
            {
                var e = (end - s) > TimeSpan.FromHours(1) ? s.AddHours(1) : end;
                slots.Add(new Entry.HourSlot(slots.Count + 1, s, e));
                s = e;
            }
        }
        return slots;
    }
}

public sealed record WorkPeriod(TimeOnly Start, TimeOnly End);

/// <summary>Một chuyền (DANH_SACH_CHUYEN). Mã không đổi; tên là chữ hiện trên TV và trong file Excel.</summary>
public sealed record LineDef(string Code, string Name, string? Leader = null, bool Active = true);

/// <summary>Một mã sản phẩm (DANH_SACH_SAN_PHAM). Mã luôn là chữ, kể cả mã toàn số như "883".</summary>
public sealed record ProductDef(string Code, string? Name = null, string? Note = null, bool Active = true);

/// <summary>Một dòng của các danh sách chọn: lý do không đạt, loại lỗi.</summary>
public sealed record ListItem(string Name, string? Note = null);

public static class CalendarKinds
{
    /// <summary>Ngày thường (T2–T7) được nghỉ.</summary>
    public const string Off = "Nghỉ";

    /// <summary>Chủ nhật đi làm.</summary>
    public const string Extra = "Làm bù";
}

/// <summary>Một dòng LICH_LAM_VIEC: Chủ nhật mặc định nghỉ, các ngày khác mặc định làm.</summary>
public sealed record CalendarDay(DateOnly Date, string Kind, string? Note = null);

/// <summary>Mục tiêu tháng của một mã sản phẩm (MUC_TIEU_THANG). Month luôn là ngày 1 của tháng.</summary>
public sealed record MonthTarget(DateOnly Month, string ProductCode, decimal Target, string? Note = null);

/// <summary>
/// Một dòng NHAP_LIEU: kế hoạch và sản lượng từng giờ của một chuyền trong một ngày.
/// Chỉ chứa số người nhập; các cột tính (mục tiêu ngày, % đạt...) do <see cref="DisplayCalculator"/> tính.
/// </summary>
public sealed record DayEntry
{
    public const int MaxHours = 12;

    public required DateOnly Date { get; init; }
    public required string LineCode { get; init; }
    public string? ProductCode { get; init; }
    public string? ShiftCode { get; init; }
    public decimal? HourlyTarget { get; init; }

    /// <summary>Sản lượng GIỜ 1..12, luôn đủ 12 phần tử (null = chưa nhập).</summary>
    public IReadOnlyList<decimal?> Hours { get; init; } = new decimal?[MaxHours];

    public string? Status { get; init; }
    public string? Note { get; init; }
    public decimal? Workers { get; init; }
    public string? Reason { get; init; }
    public decimal? DowntimeMinutes { get; init; }

    /// <summary>
    /// PPH mục tiêu của chuyền ngày này (nhân viên bấm giờ đo trên chuyền): số cái một người làm trong một giờ.
    /// Có PPH và số công nhân thì MỤC TIÊU MỖI GIỜ = PPH × số công nhân (xem <see cref="TargetFromPph"/>).
    /// </summary>
    public decimal? PphTarget { get; init; }

    /// <summary>MT/giờ = ROUND(PPH mục tiêu × số công nhân, 0). Thiếu một trong hai thì null (nhập MT/giờ tay như cũ).</summary>
    public static decimal? TargetFromPph(decimal? pphTarget, decimal? workers) =>
        pphTarget is > 0 && workers is > 0 ? Math.Round(pphTarget.Value * workers.Value, 0, MidpointRounding.AwayFromZero) : null;

    public bool HasHours => Hours.Any(h => h is not null);
    public decimal HoursTotal => Hours.Sum(h => h ?? 0);
}

/// <summary>Một lần ghi hàng lỗi (HANG_LOI). ImageFiles: các tên file ảnh cách nhau bởi "; ".</summary>
public sealed record DefectRow
{
    public long Id { get; init; }
    public required DateOnly Date { get; init; }
    public TimeOnly? Time { get; init; }
    public required string LineCode { get; init; }
    public string? DefectType { get; init; }
    public decimal? Quantity { get; init; }
    public string? ImageFiles { get; init; }
    public string? Note { get; init; }
}

/// <summary>Toàn bộ dữ liệu sản xuất tại một thời điểm. Dữ liệu nhỏ (vài nghìn dòng/năm) nên giữ hết trong bộ nhớ.</summary>
public sealed record ProductionData
{
    public IReadOnlyList<ShiftDef> Shifts { get; init; } = [];
    public IReadOnlyList<LineDef> Lines { get; init; } = [];
    public IReadOnlyList<ProductDef> Products { get; init; } = [];
    public IReadOnlyList<ListItem> Reasons { get; init; } = [];
    public IReadOnlyList<ListItem> DefectTypes { get; init; } = [];
    public IReadOnlyList<CalendarDay> Calendar { get; init; } = [];
    public IReadOnlyList<MonthTarget> MonthTargets { get; init; } = [];
    public IReadOnlyList<DayEntry> Entries { get; init; } = [];
    public IReadOnlyList<DefectRow> Defects { get; init; } = [];
    /// <summary>Video cho cảnh Video trên TV, theo thứ tự phát.</summary>
    public IReadOnlyList<TvVideo> Videos { get; init; } = [];

    /// <summary>Ngày chọn tay để TV hiện (ô J1 của HIEN_THI). Null = ngày mới nhất có dữ liệu.</summary>
    public DateOnly? DisplayDateOverride { get; init; }

    public static ProductionData Empty { get; } = new();

    public LineDef? FindLine(string? codeOrName) =>
        codeOrName is null ? null
        : Lines.FirstOrDefault(l => Same(l.Code, codeOrName)) ?? Lines.FirstOrDefault(l => Same(l.Name, codeOrName));

    public string LineName(string code) => Lines.FirstOrDefault(l => Same(l.Code, code))?.Name ?? code;

    /// <summary>So sánh mã/tên như Excel: không phân biệt hoa thường, bỏ khoảng trắng hai đầu.</summary>
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Bố cục cảnh Video trên TV.</summary>
public static class TvVideoLayouts
{
    /// <summary>A: đầu trang như các cảnh khác, video bên trái, khung nội dung bên phải, banner dưới cùng.</summary>
    public const string Side = "A";

    /// <summary>B: video phủ gần cả màn, tiêu đề và nội dung đè lên video, banner sát đáy.</summary>
    public const string Full = "B";

    public static string Normalize(string? layout) =>
        string.Equals(layout?.Trim(), Full, StringComparison.OrdinalIgnoreCase) ? Full : Side;
}

/// <summary>
/// Một video cho cảnh "Video" trên TV (trang quản lý, tab Video TV). Không liên quan video hàng lỗi.
/// File nằm ở images\video_tv. Screens: null = mọi TV; hoặc danh sách cách nhau bởi dấu phẩy gồm số TV mạng ("1,3")
/// và "hdmi" cho màn hình cắm thẳng vào máy chủ.
/// </summary>
public sealed record TvVideo
{
    public long Id { get; init; }
    public required string Title { get; init; }
    /// <summary>Nội dung, mỗi dòng một ý.</summary>
    public string? Content { get; init; }
    public string? Banner { get; init; }
    /// <summary>Màu nền banner dạng #RRGGBB.</summary>
    public string? BannerColor { get; init; }
    /// <summary>Banner chữ chạy từ phải sang trái.</summary>
    public bool BannerScroll { get; init; }
    public string? FileName { get; init; }
    public long? SizeBytes { get; init; }
    /// <summary>Độ dài video (giây), trình duyệt đọc lúc tải lên. Null = chưa biết.</summary>
    public decimal? DurationSeconds { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public bool Enabled { get; init; } = true;
    public int Order { get; init; }
    /// <summary>Phát tối đa bao nhiêu giây rồi chuyển cảnh. Null = phát hết video.</summary>
    public int? MaxSeconds { get; init; }
    public bool Sound { get; init; }
    public string? Screens { get; init; }
    public string Layout { get; init; } = TvVideoLayouts.Side;
}
