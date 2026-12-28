using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using DisplayBoard.Core.Data;
using DisplayBoard.Core.Entry;
using DisplayBoard.Core.Models;
using DisplayBoard.Core.Processing;
using DisplayBoard.Core.Update;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DisplayBoard.Server;

/// <summary>
/// Trang quản lý /quan-ly (bản 4.x): kế hoạch và số liệu mọi ngày, mục tiêu tháng, danh mục, nhật ký sửa, xuất Excel,
/// nhập dữ liệu từ file Excel cũ. Đăng nhập bằng mã PIN như /nhap; chỉ người được đánh dấu "Quản lý" mới vào được.
/// </summary>
internal sealed class AdminApi(EntryApi auth, DataMaintenance maintenance, TimeProvider time, Func<DisplayConfiguration> config,
    UpdateService? updates = null)
{
    private static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(30);
    /// <summary>Sửa phiếu lỗi và danh sách ảnh của nó tuần tự: đọc lại phiếu mới nhất rồi mới ghi, không ghi đè thay đổi của người khác.</summary>
    private static readonly object DefectLock = new();
    private readonly ConcurrentDictionary<string, (ImportPreview Preview, DateTimeOffset At)> _imports = new(StringComparer.Ordinal);

    /// <summary>Sửa danh sách video và file của nó tuần tự.</summary>
    private static readonly object VideoLock = new();

    private ProductionStore Store => maintenance.Database.Store;

    private TvVideoFiles VideoFiles => new(() => config().ResolveImagesFolder());

    public sealed record EntryRequest(string? Line, DateOnly Date, string? ProductCode, string? ShiftCode, decimal? HourlyTarget,
        List<decimal?>? Hours, decimal? Workers, string? Reason, decimal? DowntimeMinutes, string? Status, string? Note, decimal? PphTarget = null);
    public sealed record DefectRequest(long Id, DateOnly Date, string? Time, string? Line, string? DefectType, decimal? Quantity, string? Note);
    public sealed record TargetsRequest(DateOnly Month, List<TargetItem>? Targets);
    public sealed record TargetItem(string? ProductCode, decimal Target, string? Note);
    public sealed record ShiftItem(string? Code, string? Name, List<string?>? Periods, bool Active);
    public sealed record DisplayDateRequest(DateOnly? Date);
    public sealed record VideoRequest(long Id, string? Title, string? Content, string? Banner, string? BannerColor, bool BannerScroll,
        DateOnly? From, DateOnly? To, bool Enabled, int? MaxSeconds, bool Sound, List<string>? Screens, string? Layout);

    public void Map(WebApplication app)
    {
        app.MapGet("/quan-ly", () => WebAssets.Result("quanly.html"));

        app.MapGet("/api/quanly/catalog", (HttpContext http, CancellationToken _) => Run(http, _ => Catalog(Store.Load())));

        app.MapGet("/api/quanly/day", (HttpContext http, DateOnly? date) => Run(http, _ =>
        {
            var data = Store.Load();
            var day = date ?? DisplayCalculator.DisplayDate(data) ?? Today();
            return Day(data, day);
        }));

        app.MapPost("/api/quanly/entry", (HttpContext http, EntryRequest request) => Run(http, user =>
        {
            var data = Store.Load();
            var line = data.FindLine(request.Line) ?? throw new EntryException($"Không có chuyền \"{request.Line}\".");
            var product = request.ProductCode is { Length: > 0 } p
                ? data.Products.FirstOrDefault(x => ProductionData.Same(x.Code, p))?.Code ?? throw new EntryException($"Không có mã sản phẩm \"{p}\".")
                : null;
            var shift = request.ShiftCode is { Length: > 0 } s
                ? data.Shifts.FirstOrDefault(x => ProductionData.Same(x.Code, s))?.Code ?? throw new EntryException($"Không có mã ca \"{s}\".")
                : null;
            var hours = (request.Hours ?? []).Take(DayEntry.MaxHours).ToList();
            while (hours.Count < DayEntry.MaxHours)
                hours.Add(null);
            if (hours.Any(h => h is < 0) || request.HourlyTarget is < 0 || request.Workers is < 0 || request.DowntimeMinutes is < 0 || request.PphTarget is < 0)
                throw new EntryException("Số không được âm.");
            var pph = request.PphTarget is > 0 ? request.PphTarget : null;
            if (pph is not null && request.Workers is not > 0)
                throw new EntryException($"{line.Name}: có PPH mục tiêu thì phải nhập số người để tính MT/giờ.");
            Store.SaveEntry(new DayEntry
            {
                Date = request.Date, LineCode = line.Code, ProductCode = product, ShiftCode = shift, PphTarget = pph,
                // Có PPH thì MT/giờ = PPH × số người.
                HourlyTarget = DayEntry.TargetFromPph(pph, request.Workers) ?? request.HourlyTarget,
                Hours = hours, Workers = request.Workers, Reason = request.Reason, DowntimeMinutes = request.DowntimeMinutes,
                Status = request.Status, Note = request.Note,
            }, user.Name);
            return Day(Store.Load(), request.Date);
        }));

        app.MapDelete("/api/quanly/entry", (HttpContext http, DateOnly date, string line) => Run(http, user =>
        {
            var def = Store.Load().FindLine(line) ?? throw new EntryException($"Không có chuyền \"{line}\".");
            Store.DeleteEntry(date, def.Code, user.Name);
            return Day(Store.Load(), date);
        }));

        // Chép kế hoạch (mã sản phẩm, ca, mục tiêu, số người, PPH mục tiêu) của ngày làm gần nhất sang ngày này cho các chuyền chưa có dòng.
        app.MapPost("/api/quanly/copy-plan", (HttpContext http, DateOnly date) => Run(http, user =>
        {
            var data = Store.Load();
            foreach (var line in data.Lines.Where(l => l.Active && DisplayCalculator.Entry(data, date, l.Code) is null))
            {
                var last = data.Entries.Where(e => e.Date < date && ProductionData.Same(e.LineCode, line.Code)
                        && e.ProductCode is not null && e.ShiftCode is not null && e.HourlyTarget is not null)
                    .MaxBy(e => e.Date);
                if (last is not null)
                    Store.SavePlan(date, line.Code, last.ProductCode!, last.ShiftCode!, last.HourlyTarget!.Value, user.Name, last.Workers, last.PphTarget);
            }
            return Day(Store.Load(), date);
        }));

        app.MapPost("/api/quanly/defect", (HttpContext http, DefectRequest request) => Run(http, user =>
        {
            lock (DefectLock)
                return SaveDefect(request, user);
        }));

        app.MapDelete("/api/quanly/defect/{id:long}", (HttpContext http, long id) => Run(http, user =>
        {
            DefectRow defect;
            lock (DefectLock)
            {
                defect = Store.Load().Defects.FirstOrDefault(d => d.Id == id) ?? throw new EntryException("Phiếu hàng lỗi không còn.");
                Store.DeleteDefect(id, user.Name);
                DeletePhotosNoLongerUsed(PhotoFiles(defect.ImageFiles));
            }
            return Day(Store.Load(), defect.Date);
        }));

        // Ảnh/video phiếu lỗi: xem, thêm (tối đa 4 tệp mỗi phiếu), bỏ. Lưu ở images\hang_loi như tệp gửi từ /nhap.
        // Video phát thẳng trong thẻ <video> (tải từng đoạn) nên nhận mã phiên ở ?token= và hỗ trợ Range.
        app.MapGet("/api/quanly/defect-photo", (HttpContext http, string? file) =>
        {
            if (Deny(http, out _, allowQueryToken: true) is { } denied)
                return denied;
            var path = auth.Service.DefectPhotoPath(file);
            return path is null ? Error("Không tìm thấy ảnh hoặc video.", StatusCodes.Status404NotFound)
                : Results.File(path, ContentTypes.ForFile(path), enableRangeProcessing: true);
        });

        app.MapPost("/api/quanly/defect/{id:long}/photos", (HttpContext http, long id) => Run(http, async user =>
        {
            var defect = Store.Load().Defects.FirstOrDefault(d => d.Id == id) ?? throw new EntryException("Phiếu hàng lỗi không còn.");
            if (!http.Request.HasFormContentType)
                throw new EntryException("Chưa chọn ảnh hoặc video.");
            EntryApi.AllowMediaUpload(http);
            var form = await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false);
            var room = RoomFor(defect);
            if (form.Files.Count > room)
                throw new EntryException(TooManyPhotos(room));
            var photos = await EntryApi.ReadPhotosAsync(form.Files, room, http.RequestAborted).ConfigureAwait(false);
            if (photos.Count == 0)
                throw new EntryException("Chưa chọn ảnh hoặc video.");
            var names = await auth.Service.SaveDefectPhotosAsync(Store.Load().LineName(defect.LineCode), photos, http.RequestAborted).ConfigureAwait(false);
            lock (DefectLock)
            {
                // Đọc lại phiếu sau khi lưu ảnh: trong lúc tải ảnh lên có thể người khác đã sửa, xoá phiếu hoặc thêm ảnh.
                try
                {
                    defect = Store.Load().Defects.FirstOrDefault(d => d.Id == id) ?? throw new EntryException("Phiếu hàng lỗi không còn.");
                    if (names.Count > RoomFor(defect))
                        throw new EntryException(TooManyPhotos(RoomFor(defect)));
                }
                catch
                {
                    foreach (var name in names)
                        auth.Service.DeleteDefectPhoto(name);
                    throw;
                }
                Store.UpdateDefect(defect with { ImageFiles = string.Join("; ", PhotoFiles(defect.ImageFiles).Concat(names)) }, user.Name);
            }
            return Day(Store.Load(), defect.Date);
        }));

        app.MapDelete("/api/quanly/defect/{id:long}/photos", (HttpContext http, long id, string? file) => Run(http, user =>
        {
            DefectRow defect;
            lock (DefectLock)
            {
                defect = Store.Load().Defects.FirstOrDefault(d => d.Id == id) ?? throw new EntryException("Phiếu hàng lỗi không còn.");
                var files = PhotoFiles(defect.ImageFiles);
                if (files.RemoveAll(f => f == file) == 0)
                    throw new EntryException("Ảnh/video này không còn trong phiếu.");
                Store.UpdateDefect(defect with { ImageFiles = files.Count == 0 ? null : string.Join("; ", files) }, user.Name);
                DeletePhotosNoLongerUsed([file!]);
            }
            return Day(Store.Load(), defect.Date);
        }));

        // ---------- Quản lý video (cảnh Video trên TV) ----------

        app.MapGet("/api/quanly/videos", (HttpContext http, CancellationToken _) => Run(http, _ => Videos(Store.Load())));

        app.MapPost("/api/quanly/video", (HttpContext http, VideoRequest request) => Run(http, user =>
        {
            lock (VideoLock)
            {
                var title = string.IsNullOrWhiteSpace(request.Title) ? throw new EntryException("Chưa nhập tiêu đề.") : request.Title.Trim();
                if (request.From is { } f && request.To is { } t && t < f)
                    throw new EntryException("Ngày kết thúc phải sau ngày bắt đầu.");
                if (request.MaxSeconds is < 0)
                    throw new EntryException("Số giây không được âm.");
                if (request.BannerColor is { Length: > 0 } color && !TvVideoFiles.IsColor(color))
                    throw new EntryException($"Màu banner \"{color}\" không đúng (dạng #B91C1C).");
                var old = request.Id == 0 ? null
                    : Store.Load().Videos.FirstOrDefault(v => v.Id == request.Id) ?? throw new EntryException("Video không còn.");
                var screens = (request.Screens ?? []).Select(x => x?.Trim().ToLowerInvariant()).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                var id = Store.SaveVideo(new TvVideo
                {
                    Id = request.Id, Title = title, Content = request.Content, Banner = request.Banner, BannerColor = request.BannerColor,
                    BannerScroll = request.BannerScroll, From = request.From, To = request.To, Enabled = request.Enabled,
                    MaxSeconds = request.MaxSeconds is > 0 ? request.MaxSeconds : null, Sound = request.Sound,
                    Screens = screens.Count == 0 ? null : string.Join(",", screens), Layout = TvVideoLayouts.Normalize(request.Layout),
                    FileName = old?.FileName, SizeBytes = old?.SizeBytes, DurationSeconds = old?.DurationSeconds,
                }, user.Name);
                return Videos(Store.Load(), id);
            }
        }));

        // Tải file video lên: thân yêu cầu là nguyên file (không multipart) để tệp lớn đi thẳng xuống đĩa và trang hiện được tiến độ.
        // Độ dài (giây) do trình duyệt đọc trước khi gửi.
        app.MapPost("/api/quanly/video/{id:long}/file", (HttpContext http, long id, decimal? duration) => Run(http, async user =>
        {
            if (Store.Load().Videos.All(v => v.Id != id))
                throw new EntryException("Video không còn.");
            if (http.Request.ContentLength is > TvVideoFiles.MaxBytes)
                throw new EntryException($"Video lớn quá {TvVideoFiles.MaxBytes / 1024 / 1024} MB.");
            if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                limit.MaxRequestBodySize = TvVideoFiles.MaxBytes + 1024 * 1024;
            var files = VideoFiles;
            var name = await files.SaveAsync(id, http.Request.Body, time.GetLocalNow().DateTime, http.RequestAborted).ConfigureAwait(false);
            lock (VideoLock)
            {
                var video = Store.Load().Videos.FirstOrDefault(v => v.Id == id);
                if (video is null)
                {
                    files.Delete(name);
                    throw new EntryException("Video không còn.");
                }
                var size = files.PathOf(name) is { } path ? new FileInfo(path).Length : (long?)null;
                Store.SaveVideo(video with { FileName = name, SizeBytes = size, DurationSeconds = duration is > 0 ? Math.Round(duration.Value, 1) : null }, user.Name);
                if (video.FileName != name)
                    files.Delete(video.FileName);
                return Videos(Store.Load(), id);
            }
        }));

        app.MapPost("/api/quanly/video/{id:long}/move", (HttpContext http, long id, int delta) => Run(http, user =>
        {
            lock (VideoLock)
                Store.MoveVideo(id, delta, user.Name);
            return Videos(Store.Load(), id);
        }));

        app.MapDelete("/api/quanly/video/{id:long}", (HttpContext http, long id) => Run(http, user =>
        {
            lock (VideoLock)
            {
                var video = Store.Load().Videos.FirstOrDefault(v => v.Id == id) ?? throw new EntryException("Video không còn.");
                Store.DeleteVideo(id, user.Name);
                VideoFiles.Delete(video.FileName);
            }
            return Videos(Store.Load());
        }));

        // Xem trước video trong trang quản lý (thẻ <video> tải từng đoạn nên nhận mã phiên ở ?token=).
        app.MapGet("/api/quanly/video-file", (HttpContext http, string? file) =>
        {
            if (Deny(http, out _, allowQueryToken: true) is { } denied)
                return denied;
            var path = VideoFiles.PathOf(file);
            return path is null ? Error("Không tìm thấy video.", StatusCodes.Status404NotFound)
                : Results.File(path, ContentTypes.ForFile(path), enableRangeProcessing: true);
        });

        app.MapGet("/api/quanly/targets", (HttpContext http, DateOnly month) => Run(http, _ => Targets(Store.Load(), FirstDay(month))));

        app.MapPost("/api/quanly/targets", (HttpContext http, TargetsRequest request) => Run(http, user =>
        {
            var month = FirstDay(request.Month);
            var data = Store.Load();
            // Mỗi mã sản phẩm một dòng mỗi tháng: hai dòng cùng mã thì báo rõ, không để SQLite từ chối cả lần lưu (lỗi 500).
            Unique((request.Targets ?? []).Select(t => t.ProductCode), "mã sản phẩm trong tháng");
            var targets = new List<MonthTarget>();
            foreach (var t in request.Targets ?? [])
            {
                if (string.IsNullOrWhiteSpace(t.ProductCode))
                    continue;
                var code = data.Products.FirstOrDefault(p => ProductionData.Same(p.Code, t.ProductCode))?.Code
                    ?? throw new EntryException($"Không có mã sản phẩm \"{t.ProductCode}\".");
                if (t.Target < 0)
                    throw new EntryException("Mục tiêu tháng không được âm.");
                targets.Add(new MonthTarget(month, code, t.Target, t.Note));
            }
            Store.SaveMonthTargets(month, targets, user.Name);
            return Targets(Store.Load(), month);
        }));

        app.MapPost("/api/quanly/lines", (HttpContext http, List<LineDef> lines) => Run(http, user =>
        {
            Unique(lines.Select(l => l.Code), "mã chuyền");
            Unique(lines.Select(l => l.Name), "tên chuyền");
            Store.SaveLines(lines.Select(l => l with { Code = Need(l.Code, "mã chuyền"), Name = Need(l.Name, "tên chuyền") }).ToList(), user.Name);
            return Catalog(Store.Load());
        }));

        app.MapPost("/api/quanly/products", (HttpContext http, List<ProductDef> products) => Run(http, user =>
        {
            Unique(products.Select(p => p.Code), "mã sản phẩm");
            Store.SaveProducts(products.Select(p => p with { Code = Need(p.Code, "mã sản phẩm") }).ToList(), user.Name);
            return Catalog(Store.Load());
        }));

        app.MapPost("/api/quanly/shifts", (HttpContext http, List<ShiftItem> shifts) => Run(http, user =>
        {
            Unique(shifts.Select(s => s.Code), "mã ca");
            Store.SaveShifts(shifts.Select(ToShift).ToList(), user.Name);
            return Catalog(Store.Load());
        }));

        app.MapPost("/api/quanly/reasons", (HttpContext http, List<ListItem> items) => Run(http, user =>
        {
            Store.SaveReasons(Items(items), user.Name);
            return Catalog(Store.Load());
        }));

        app.MapPost("/api/quanly/defect-types", (HttpContext http, List<ListItem> items) => Run(http, user =>
        {
            Store.SaveDefectTypes(Items(items), user.Name);
            return Catalog(Store.Load());
        }));

        app.MapPost("/api/quanly/calendar", (HttpContext http, List<CalendarDay> days) => Run(http, user =>
        {
            if (days.FirstOrDefault(d => d.Kind is not (CalendarKinds.Off or CalendarKinds.Extra)) is { } bad)
                throw new EntryException($"Ngày {bad.Date:dd/MM/yyyy}: loại phải là \"{CalendarKinds.Off}\" hoặc \"{CalendarKinds.Extra}\".");
            if (days.GroupBy(d => d.Date).FirstOrDefault(g => g.Count() > 1) is { } twice)
                throw new EntryException($"Ngày {twice.Key:dd/MM/yyyy} có hai dòng.");
            Store.SaveCalendar(days, user.Name);
            return Catalog(Store.Load());
        }));

        app.MapPost("/api/quanly/display-date", (HttpContext http, DisplayDateRequest request) => Run(http, user =>
        {
            Store.SetDisplayDateOverride(request.Date, user.Name);
            return Catalog(Store.Load());
        }));

        // Cập nhật phần mềm (tab "Cập nhật"): xem bản đang chạy, kiểm tra bản mới trên GitHub, tải và cài.
        app.MapGet("/api/quanly/update", (HttpContext http, CancellationToken _) => Run(http, _ => UpdateView(Updates.Status)));

        // Không gắn với yêu cầu: đóng trang giữa chừng thì máy chủ vẫn kiểm tra xong.
        app.MapPost("/api/quanly/update/check", (HttpContext http, CancellationToken _) =>
            Run(http, async _ => (object)UpdateView(await Updates.CheckAsync(CancellationToken.None).ConfigureAwait(false))));

        app.MapPost("/api/quanly/update/install", (HttpContext http, CancellationToken ct) => Run(http, user =>
        {
            var status = Updates.Status;
            if (status.Stage != UpdateStage.Idle)
                throw new EntryException("Đang cập nhật, chờ một chút.");
            if (!status.UpdateAvailable)
                throw new EntryException("Chưa có bản mới để cài. Bấm \"Kiểm tra bản mới\" trước.");
            // Tải và cài chạy nền trên máy chủ; trang hỏi lại trạng thái mỗi giây.
            _ = Task.Run(() => Updates.InstallAsync(user.Name, CancellationToken.None));
            return UpdateView(Updates.Status with { Stage = UpdateStage.Downloading, DownloadPercent = 0, Message = "Đang bắt đầu tải..." });
        }));

        app.MapGet("/api/quanly/audit", (HttpContext http, CancellationToken _) => Run(http, _ => Store.Audit(300)));

        app.MapGet("/api/quanly/export", (HttpContext http, DateOnly? date, DateOnly? month) =>
        {
            if (Manager(http) is null)
                return Error("Cần đăng nhập bằng PIN của quản lý.", StatusCodes.Status401Unauthorized);
            try
            {
                var file = month is { } m ? maintenance.ExportMonth(m) : maintenance.ExportDay(date ?? Today());
                return Results.File(file.Content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.FileName);
            }
            catch (InvalidOperationException ex)
            {
                return Error(ex.Message, StatusCodes.Status400BadRequest);
            }
        });

        // Nhập file Excel 3.x: bước 1 đọc và so số (chưa ghi), bước 2 xác nhận thì thay toàn bộ dữ liệu.
        app.MapPost("/api/quanly/import", (HttpContext http, CancellationToken ct) => Run(http, async user =>
        {
            if (!http.Request.HasFormContentType)
                throw new EntryException("Chưa chọn file Excel.");
            var form = await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false);
            var file = form.Files.FirstOrDefault() ?? throw new EntryException("Chưa chọn file Excel.");
            var path = Path.Combine(Path.GetTempPath(), $"displayboard-import-{Guid.NewGuid():N}.xlsx");
            await using (var stream = File.Create(path))
                await file.CopyToAsync(stream, http.RequestAborted).ConfigureAwait(false);
            ImportPreview preview;
            try
            {
                preview = DataMaintenance.PreviewImport(path);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new EntryException($"Không đọc được file {file.FileName}: {ex.Message}");
            }
            finally
            {
                File.Delete(path);
            }
            preview = preview with { Path = file.FileName };
            foreach (var old in _imports.Where(i => i.Value.At + PreviewLifetime < time.GetUtcNow()).Select(i => i.Key).ToList())
                _imports.TryRemove(old, out _);
            var id = Guid.NewGuid().ToString("N");
            _imports[id] = (preview, time.GetUtcNow());
            return ImportSummary(id, preview);
        }));

        app.MapPost("/api/quanly/import/{id}", (HttpContext http, string id) => Run(http, user =>
        {
            if (!_imports.TryRemove(id, out var item))
                throw new EntryException("Bản đọc file đã hết hạn. Chọn lại file.");
            maintenance.ApplyImport(item.Preview, user.Name);
            return Catalog(Store.Load());
        }));
    }

    // ---------- Dữ liệu trả về ----------

    private object Catalog(ProductionData data) => new
    {
        Today = Today(),
        DisplayDate = DisplayCalculator.DisplayDate(data),
        data.DisplayDateOverride,
        Lines = data.Lines,
        Products = data.Products,
        Shifts = data.Shifts.Select(s => new
        {
            s.Code, s.Name, s.Active, s.Hours,
            Periods = s.Periods.Select(p => $"{p.Start:HH\\:mm}-{p.End:HH\\:mm}"),
        }),
        data.Reasons,
        data.DefectTypes,
        Calendar = data.Calendar.OrderByDescending(c => c.Date),
        Months = data.Entries.Select(e => FirstDay(e.Date)).Append(FirstDay(Today())).Distinct().OrderDescending(),
        maintenance.Database.FilePath,
    };

    private static object Day(ProductionData data, DateOnly date)
    {
        var sheet = DisplayCalculator.Compute(data with { Lines = data.Lines.Select(l => l with { Active = true }).ToList() }, date);
        return new
        {
            Date = date,
            Lines = data.Lines.Select(l =>
            {
                var e = DisplayCalculator.Entry(data, date, l.Code);
                var shown = sheet.Lines.FirstOrDefault(r => r.Line == l.Name);
                return new
                {
                    l.Code, l.Name, l.Active,
                    Entry = e is null ? null : new
                    {
                        e.ProductCode, e.ShiftCode, e.HourlyTarget, e.Hours, e.Workers, e.PphTarget, e.Reason, e.DowntimeMinutes, e.Status, e.Note,
                        DailyTarget = DisplayCalculator.DailyTarget(data, e),
                        Actual = e.HoursTotal,
                        Slots = data.Shifts.FirstOrDefault(s => ProductionData.Same(s.Code, e.ShiftCode))?.Slots()
                            .Select(s => $"{s.Start:HH\\:mm}-{s.End:HH\\:mm}"),
                    },
                    shown?.DailyRate,
                    shown?.Defects,
                    shown?.Pph,
                    shown?.PphTarget,
                    // Số người và PPH mục tiêu của ngày làm gần nhất trước đó: trang quản lý điền sẵn cho dòng chưa nhập.
                    LastWorkers = data.Entries.Where(x => ProductionData.Same(x.LineCode, l.Code) && x.Date < date && x.Workers is not null)
                        .OrderByDescending(x => x.Date).Select(x => x.Workers).FirstOrDefault(),
                    // PPH lấy đúng ngày làm gần nhất (kể cả khi ngày đó bỏ PPH để nhập MT/giờ tay), không lùi về PPH cũ hơn.
                    LastPph = data.Entries.Where(x => ProductionData.Same(x.LineCode, l.Code) && x.Date < date)
                        .MaxBy(x => x.Date)?.PphTarget,
                };
            }),
            Defects = data.Defects.Where(d => d.Date == date).OrderBy(d => d.Id).Select(d => new
            {
                d.Id, d.Date, Time = d.Time?.ToString("HH:mm", CultureInfo.InvariantCulture), Line = data.LineName(d.LineCode),
                d.DefectType, d.Quantity, d.ImageFiles, d.Note,
            }),
        };
    }

    /// <summary>Danh sách video và các TV để chọn "Chiếu trên". Selected = video vừa lưu (trang mở sẵn để sửa tiếp).</summary>
    private object Videos(ProductionData data, long? selected = null)
    {
        var files = VideoFiles;
        return new
        {
            Selected = selected,
            MaxMb = TvVideoFiles.MaxBytes / 1024 / 1024,
            Screens = config().ResolveNetworkScreens().Select(s => new
            {
                Id = s.Number.ToString(CultureInfo.InvariantCulture),
                Name = string.IsNullOrWhiteSpace(s.Name) ? $"TV{s.Number}" : s.Name.Trim(),
                // TV đã có cảnh Video trong vòng xoay chưa: chưa có thì trang nhắc thêm ở app trên máy chủ.
                HasScene = s.Playlist.Any(p => p.ViewId == Core.Display.ViewIds.Video),
            }).Append(new { Id = TvVideoItem.ServerScreen, Name = "Màn hình HDMI", HasScene = true }),
            Videos = data.Videos.Select(v => new
            {
                v.Id, v.Title, v.Content, v.Banner, BannerColor = v.BannerColor ?? TvVideoItem.DefaultBannerColor, v.BannerScroll,
                v.FileName, v.SizeBytes, v.DurationSeconds, v.From, v.To, v.Enabled, v.MaxSeconds, v.Sound,
                Screens = TvVideoFiles.ParseScreens(v.Screens), v.Layout,
                FileMissing = v.FileName is not null && files.PathOf(v.FileName) is null,
            }),
        };
    }

    private static object Targets(ProductionData data, DateOnly month) => new
    {
        Month = month,
        Targets = data.MonthTargets.Where(t => t.Month == month).Select(t => new
        {
            t.ProductCode, t.Target, t.Note,
            Done = DisplayCalculator.ProductOutput(data, t.ProductCode, month, month.AddMonths(1).AddDays(-1)),
        }),
        WorkingDays = DisplayCalculator.WorkingDays(data.Calendar, month, month.AddMonths(1).AddDays(-1)),
    };

    private static object ImportSummary(string id, ImportPreview preview)
    {
        var data = preview.Result.Data;
        return new
        {
            Id = id,
            File = preview.Path,
            Lines = data.Lines.Count,
            Products = data.Products.Count,
            Entries = data.Entries.Count,
            Defects = data.Defects.Count,
            From = data.Entries.Count == 0 ? (DateOnly?)null : data.Entries.Min(e => e.Date),
            To = data.Entries.Count == 0 ? (DateOnly?)null : data.Entries.Max(e => e.Date),
            preview.Result.Warnings,
            preview.Check.HasExcelValues,
            preview.Check.Mismatches,
            Rows = preview.Check.Rows.Where(r => !r.Matches).Take(50),
            preview.Check.DisplayDifferences,
            Checked = preview.Check.Rows.Count,
        };
    }

    // ---------- Phụ ----------

    private UpdateService Updates => updates ?? throw new EntryException("Máy chủ này không bật cập nhật qua trình duyệt.");

    private static object UpdateView(UpdateStatus s) => new
    {
        s.CurrentVersion,
        Stage = s.Stage.ToString(),
        s.UpdateAvailable,
        s.CheckedAt,
        s.DownloadPercent,
        s.Message,
        s.Error,
        Latest = s.Latest is { } r
            ? new { Version = r.Version.ToString(3), r.Title, r.Notes, r.PublishedAt, r.InstallerName, SizeMb = Math.Round(r.InstallerSize / 1048576.0, 1), r.PageUrl }
            : null,
    };

    private EntryUser? Manager(HttpContext http) =>
        auth.Authenticate(http) is { Manager: true } user && ManagerPinProblem(user) is null ? user : null;

    /// <summary>PIN quản lý cũ (bản 4.0.0 cho phép 4 số) phải đổi sang PIN dài hơn mới vào được trang quản lý.</summary>
    private static string? ManagerPinProblem(EntryUser user) =>
        user.Pin.Trim().Length < EntryUser.MinManagerPinLength
            ? $"PIN của {user.Name} quá ngắn cho quyền quản lý. Đổi sang PIN ít nhất {EntryUser.MinManagerPinLength} số ở app trên máy chủ (tab Nhập liệu) rồi đăng nhập lại."
            : null;

    private object SaveDefect(DefectRequest request, EntryUser user)
    {
        var data = Store.Load();
        var line = data.FindLine(request.Line) ?? throw new EntryException($"Không có chuyền \"{request.Line}\".");
        if (request.Quantity is not > 0)
            throw new EntryException("Số lượng hàng lỗi phải lớn hơn 0.");
        TimeOnly? at = string.IsNullOrWhiteSpace(request.Time) ? null
            : TimeOnly.TryParse(request.Time, CultureInfo.InvariantCulture, out var t) ? t : throw new EntryException($"Giờ \"{request.Time}\" không đúng.");
        var old = data.Defects.FirstOrDefault(d => d.Id == request.Id);
        var row = new DefectRow
        {
            Id = request.Id, Date = request.Date, Time = at, LineCode = line.Code, DefectType = request.DefectType?.Trim(),
            Quantity = request.Quantity, Note = request.Note, ImageFiles = old?.ImageFiles,
        };
        if (old is null)
            Store.AddDefect(row, user.Name);
        else
            Store.UpdateDefect(row, user.Name);
        return Day(Store.Load(), request.Date);
    }

    private static int RoomFor(DefectRow defect)
    {
        var room = EntryService.MaxPhotos - PhotoFiles(defect.ImageFiles).Count;
        return room > 0 ? room : throw new EntryException(TooManyPhotos(0));
    }

    private static string TooManyPhotos(int room) =>
        $"Mỗi phiếu lỗi tối đa {EntryService.MaxPhotos} ảnh/video (phiếu này còn thêm được {Math.Max(0, room)} tệp).";

    private static List<string> PhotoFiles(string? imageFiles) =>
        (imageFiles ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Xoá file ảnh không còn phiếu lỗi nào dùng (một file có thể được nhập lại vào nhiều phiếu từ Excel cũ).</summary>
    private void DeletePhotosNoLongerUsed(IEnumerable<string> files)
    {
        // So theo tên không đuôi: phiếu nhập từ Excel cũ có thể ghi "anh1" mà file thật là anh1.jpg (ImageResolver tự thử đuôi ảnh).
        var used = Store.Load().Defects.SelectMany(d => PhotoFiles(d.ImageFiles)).Select(f => Path.GetFileNameWithoutExtension(f))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.Where(f => !used.Contains(Path.GetFileNameWithoutExtension(f))))
            auth.Service.DeleteDefectPhoto(file);
    }

    /// <summary>Kiểm tra đăng nhập quản lý; null là được phép.</summary>
    private IResult? Deny(HttpContext http) => Deny(http, out _);

    private IResult? Deny(HttpContext http, out EntryUser user, bool allowQueryToken = false)
    {
        var found = auth.Authenticate(http, allowQueryToken);
        user = found!;
        if (found is null)
            return Error("Phiên đăng nhập đã hết. Nhập lại mã PIN.", StatusCodes.Status401Unauthorized);
        if (!user.Manager)
            return Error($"{user.Name} không phải quản lý. Trang này chỉ dành cho quản lý.", StatusCodes.Status403Forbidden);
        if (ManagerPinProblem(user) is { } pinProblem)
            return Error(pinProblem, StatusCodes.Status403Forbidden);
        return null;
    }

    private Task<IResult> Run(HttpContext http, Func<EntryUser, object> action) => Run(http, user => Task.FromResult(action(user)));

    private async Task<IResult> Run(HttpContext http, Func<EntryUser, Task<object>> action)
    {
        if (Deny(http, out var user) is { } denied)
            return denied;
        try
        {
            var result = await action(user).ConfigureAwait(false);
            return Results.Text(JsonSerializer.Serialize(result, BoardServer.Json), "application/json; charset=utf-8");
        }
        catch (Exception ex) when (ex is EntryException or InvalidOperationException or ArgumentException)
        {
            return Error(ex.Message, StatusCodes.Status400BadRequest);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            // Dữ liệu vi phạm ràng buộc (trùng khoá...): không ghi gì (transaction đã huỷ), báo lỗi thay vì "Lỗi máy chủ (500)".
            return Error($"Không lưu được, dữ liệu chưa thay đổi: {ex.Message}", StatusCodes.Status400BadRequest);
        }
    }

    private DateOnly Today() => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private static DateOnly FirstDay(DateOnly d) => new(d.Year, d.Month, 1);

    private static string Need(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new EntryException($"Có dòng chưa nhập {what}.") : value.Trim();

    private static void Unique(IEnumerable<string?> values, string what)
    {
        if (values.Where(v => !string.IsNullOrWhiteSpace(v)).GroupBy(v => v!.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new EntryException($"Trùng {what} \"{twice.Key}\".");
    }

    private static List<ListItem> Items(List<ListItem> items)
    {
        var list = items.Where(i => !string.IsNullOrWhiteSpace(i.Name)).Select(i => i with { Name = i.Name.Trim() }).ToList();
        Unique(list.Select(i => i.Name), "tên");
        return list;
    }

    /// <summary>Ca gửi lên dạng "07:30-11:30" cho từng đợt (tối đa 3 đợt).</summary>
    private static ShiftDef ToShift(ShiftItem item)
    {
        var code = Need(item.Code, "mã ca");
        var periods = new List<WorkPeriod>();
        foreach (var text in (item.Periods ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Take(3))
        {
            var parts = text!.Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !TimeOnly.TryParse(parts[0], CultureInfo.InvariantCulture, out var start)
                || !TimeOnly.TryParse(parts[1], CultureInfo.InvariantCulture, out var end) || end <= start)
                throw new EntryException($"Ca {code}: đợt \"{text}\" phải dạng 07:30-11:30.");
            periods.Add(new WorkPeriod(start, end));
        }
        if (periods.Count == 0)
            throw new EntryException($"Ca {code} chưa có giờ làm.");
        return new ShiftDef(code, string.IsNullOrWhiteSpace(item.Name) ? null : item.Name.Trim(), periods, item.Active);
    }

    private static IResult Error(string message, int status) =>
        Results.Json(new { Error = message }, BoardServer.Json, statusCode: status);
}
