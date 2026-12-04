using DisplayBoard.Core.Models;

namespace DisplayBoard.Core.Processing;

/// <summary>
/// Ghép sheet HIEN_THI với nội dung phụ thành snapshot hiển thị. Không tính lại số liệu: mọi con số lấy từ Excel,
/// app chỉ gắn tên/màu/ảnh, xếp hạng theo % Excel đã tính và đổi % sang màu trạng thái.
/// </summary>
public sealed class SnapshotBuilder
{
    private static readonly string[] Palette = ["#2E86DE", "#F39C12", "#27AE60", "#8E44AD", "#E74C3C", "#16A085", "#D35400", "#C2185B", "#5D6D7E"];

    public DisplayDataSnapshot Build(DisplaySheet sheet, ContentData content, DateTimeOffset now, string? imagesFolder)
    {
        var images = new ImageResolver(imagesFolder);
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var date = sheet.Date ?? today;
        var warnings = sheet.Warnings.Concat(content.Warnings).ToList();

        var info = content.Products
            .GroupBy(p => p.ProductCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var products = sheet.Lines
            .Select((l, index) =>
            {
                var code = l.ProductCode ?? "";
                info.TryGetValue(code, out var p);
                return new ProductDaily
                {
                    Line = l.Line,
                    ProductCode = code,
                    DisplayName = code.Length == 0 ? "Chưa có kế hoạch"
                        : string.IsNullOrWhiteSpace(p?.DisplayName) ? code : p!.DisplayName!,
                    Color = string.IsNullOrWhiteSpace(p?.Color) ? Palette[index % Palette.Length] : p!.Color!,
                    ImagePath = code.Length == 0 ? null : images.ResolveProductImage(code, p?.ImageFile),
                    ShiftCode = l.ShiftCode,
                    ShiftHours = l.ShiftHours,
                    HourlyTarget = l.HourlyTarget,
                    DailyTarget = l.DailyTarget ?? 0,
                    DailyActual = l.DailyActual ?? 0,
                    HasActual = l.DailyActual is not null,
                    DailyVariance = l.DailyVariance,
                    DailyRate = l.DailyRate,
                    DailyStatus = Status(l.DailyRate),
                    Remaining = l.Remaining,
                    HoursEntered = l.HoursEntered,
                    TargetToNow = l.TargetToNow,
                    HourlyProgress = l.HourlyProgress,
                    HourlyStatus = Status(l.HourlyProgress),
                    Workers = l.Workers,
                    RunHours = l.RunHours,
                    Pph = l.Pph,
                    PphTarget = l.PphTarget,
                    PphStatus = PphStatusOf(l.Pph, l.PphTarget),
                    PreviousDay = l.PreviousDay,
                    CarriedShortfall = l.CarriedShortfall,
                    MonthTarget = l.MonthTarget,
                    MonthCumulative = l.MonthCumulative,
                    MonthRate = l.MonthRate,
                    MonthStatus = Status(l.MonthRate),
                    MonthRemaining = l.MonthRemaining,
                    LineMonthCumulative = l.LineMonthCumulative,
                    PreviousMonthShortfall = l.PreviousMonthShortfall,
                    WorkingDaysLeft = l.WorkingDaysLeft,
                    NeededPerDay = l.NeededPerDay,
                    Defects = l.Defects,
                    DefectRate = l.DefectRate,
                    DefectStatus = DefectStatusOf(l.DefectRate),
                    Hourly = l.Hourly,
                    StatusText = l.Status,
                    Note = l.Note,
                };
            })
            .ToList();

        // Hạng theo % ngày (Excel đã tính) giảm dần, rồi thực tế giảm dần, rồi thứ tự chuyền.
        var ranks = products
            .Select((p, i) => (p, i))
            .OrderByDescending(x => x.p.DailyRate ?? -1)
            .ThenByDescending(x => x.p.DailyActual)
            .ThenBy(x => x.i)
            .Select((x, rank) => (x.i, Rank: rank + 1))
            .ToDictionary(x => x.i, x => x.Rank);
        products = products.Select((p, i) => p with { Rank = ranks[i] }).ToList();

        var total = sheet.Total;
        var summary = new ProductionSummary
        {
            Date = date,
            IsToday = date == today,
            ProductCount = products.Count,
            DailyTarget = total?.DailyTarget ?? 0,
            DailyActual = total?.DailyActual ?? 0,
            DailyRate = total?.DailyRate,
            DailyStatus = Status(total?.DailyRate),
            DailyVariance = total?.DailyVariance,
            Remaining = total?.Remaining,
            TargetToNow = total?.TargetToNow,
            HourlyProgress = total?.HourlyProgress,
            Pph = total?.Pph,
            Workers = total?.Workers,
            PphTarget = total?.PphTarget,
            PphStatus = PphStatusOf(total?.Pph, total?.PphTarget),
            CarriedFromDate = products.Select(p => p.PreviousDay).FirstOrDefault(d => d is not null),
            CarriedShortfall = total?.CarriedShortfall ?? 0,
            CarriedProductCount = products.Count(p => p.CarriedShortfall > 0),
            LineMonthCumulative = total?.LineMonthCumulative,
            WorkingDaysLeft = products.Select(p => p.WorkingDaysLeft).FirstOrDefault(d => d is not null),
            Defects = total?.Defects,
            DefectRate = total?.DefectRate,
            DefectStatus = DefectStatusOf(total?.DefectRate),
            MetCount = products.Count(p => p.DailyStatus == ProgressStatus.Met),
            NotMetCount = products.Count(p => p.DailyStatus is ProgressStatus.Near or ProgressStatus.Behind),
        };

        var notices = content.Notices
            .Where(n => n.Enabled && (n.FromDate is null || n.FromDate <= today) && (n.ToDate is null || n.ToDate >= today))
            .OrderBy(n => n.Order)
            .Select(n => new Notice(n.Title, n.Content, images.ResolveImage(n.BackgroundImage), n.Order))
            .ToList();

        // Chỉ dòng có tên file ảnh; giờ ghi mới nhất lên trước, cùng giờ thì giữ thứ tự trong Excel.
        // Một dòng có thể có nhiều ảnh, tên cách nhau bởi ";" (trang nhập liệu web gửi tối đa 4 ảnh một lần): mỗi ảnh một ô.
        var colors = products.GroupBy(p => p.Line).ToDictionary(g => g.Key, g => g.First().Color);
        var photos = sheet.DefectLog
            .Where(d => !string.IsNullOrWhiteSpace(d.ImageFile))
            .SelectMany(d => d.ImageFile!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(file => (d, file)))
            .Select((x, i) => (x.d, x.file, i))
            .OrderByDescending(x => x.d.Time ?? TimeOnly.MinValue)
            .ThenBy(x => x.i)
            .Select(x => new DefectPhoto
            {
                Line = x.d.Line,
                ProductCode = x.d.ProductCode ?? "",
                Color = colors.GetValueOrDefault(x.d.Line) ?? Palette[0],
                DefectType = x.d.DefectType,
                Quantity = x.d.Quantity,
                Time = x.d.Time,
                ImageFile = x.file,
                ImagePath = images.ResolveDefectImage(x.file),
                Note = x.d.Note,
            })
            .ToList();
        foreach (var missing in photos.Where(p => p.ImagePath is null))
            warnings.Add($"Không tìm thấy ảnh hàng lỗi \"{missing.ImageFile}\" (thư mục ảnh\\{ImageResolver.DefectFolder}).");

        return new DisplayDataSnapshot(
            now,
            sheet.SheetName,
            summary,
            products,
            notices,
            content.Slogans,
            content.Settings.GetValueOrDefault("donvi") ?? "PCS",
            content.Settings.GetValueOrDefault("tencongty"),
            warnings)
        {
            DefectPhotos = photos
        };
    }

    /// <summary>Đổi % (Excel đã tính) sang màu: Đạt ≥ 100, Gần đạt 90–99, Chậm &lt; 90.</summary>
    public static ProgressStatus Status(decimal? rate) => rate switch
    {
        null => ProgressStatus.None,
        >= 100 => ProgressStatus.Met,
        >= 90 => ProgressStatus.Near,
        _ => ProgressStatus.Behind
    };

    /// <summary>Đổi tỷ lệ lỗi % (Excel đã tính) sang màu: Tốt ≤ 1, Cần chú ý ≤ 3, Cao &gt; 3.</summary>
    /// <summary>PPH so với PPH mục tiêu, cùng ngưỡng với % đạt.</summary>
    public static ProgressStatus PphStatusOf(decimal? pph, decimal? target) =>
        pph is null || target is null or 0 ? ProgressStatus.None : Status(pph.Value / target.Value * 100);

    public static ProgressStatus DefectStatusOf(decimal? rate) => rate switch
    {
        null => ProgressStatus.None,
        <= 1 => ProgressStatus.Met,
        <= 3 => ProgressStatus.Near,
        _ => ProgressStatus.Behind
    };
}
