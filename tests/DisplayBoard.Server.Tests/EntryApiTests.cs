using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using DisplayBoard.Core.Data;
using DisplayBoard.Core.Entry;
using DisplayBoard.Core.Interfaces;
using DisplayBoard.Core.Models;
using DisplayBoard.Core.Update;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayBoard.Server.Tests;

/// <summary>Trang nhập liệu /nhap: đăng nhập PIN, ghi giờ, kế hoạch, hàng lỗi kèm ảnh vào SQLite (dữ liệu nhập từ file mẫu V20).</summary>
public sealed class EntryApiTests : IAsyncLifetime
{
    /// <summary>Giờ máy chủ cố định 30/09/2026 13:42 (ngày có dữ liệu trong file mẫu V20), hẹn giờ vẫn chạy thật.</summary>
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 9, 30, 13, 42, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeConfig(DisplayConfiguration config) : IConfigurationService
    {
        public DisplayConfiguration Current { get; } = config;
        public DisplayConfiguration Load() => Current;
        public void Save(DisplayConfiguration configuration) { }
    }

    private sealed class FakeSnapshots : ISnapshotService
    {
        public DisplayDataSnapshot? Current => null;
        public LoadStatus Status => LoadStatus.NoFileSelected;
        public string? LastError => null;
        public DateTimeOffset? LastLoadedAt => null;
        public event EventHandler<DisplayDataSnapshot>? SnapshotChanged { add { } remove { } }
        public event EventHandler? StatusChanged { add { } remove { } }
        public Task ReloadAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"nhap-{Guid.NewGuid():N}");
    private readonly HttpClient _http = new();
    private static readonly DateOnly Today = new(2026, 9, 30);
    private DisplayConfiguration _config = null!;
    private ProductionDatabase _database = null!;
    private EntryService _entry = null!;
    private DataMaintenance _maintenance = null!;
    private BoardServer _server = null!;
    private UpdateService _updates = null!;

    private sealed class FakeGitHub : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    [{ "tag_name": "v9.9.9", "body": "Bản thử", "assets": [{ "name": "DisplayBoard-Setup-9.9.9.exe", "size": 3, "browser_download_url": "https://dl/x.exe" }] }]
                    """)
            });
    }

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        var port = FreePort();
        _config = new DisplayConfiguration
        {
            DataFolder = _folder,
            Server = new LanServerSettings { Port = port },
            DataEntry = new DataEntrySettings
            {
                Users =
                [
                    new EntryUser { Name = "Tổ trưởng C3", Pin = "1234", Lines = ["Chuyền 3"] },
                    new EntryUser { Name = "Quản lý", Pin = "999999", Manager = true },
                    new EntryUser { Name = "Quản lý cũ", Pin = "8888", Manager = true }
                ]
            }
        };
        var config = new FakeConfig(_config);
        var clock = new FixedClock();
        _database = new ProductionDatabase(config, clock, NullLogger<ProductionDatabase>.Instance);
        _database.Store.ReplaceAll(V20Importer.Read(Path.Combine(RepoRoot(), "samples", "Theo_doi_san_luong_V20_mau.xlsx")).Data, "test", "V20");
        _entry = new EntryService(config, _database, clock, NullLogger<EntryService>.Instance);
        _maintenance = new DataMaintenance(_database, config, clock, NullLogger<DataMaintenance>.Instance);
        // GitHub giả: có bản 9.9.9. Không chạy bộ cài thật.
        _updates = new UpdateService(clock, NullLogger<UpdateService>.Instance, http: new HttpClient(new FakeGitHub()),
            launch: (_, _) => { }, currentVersion: "4.2.0", downloadFolder: Path.Combine(_folder, "updates"));
        _server = new BoardServer(new FakeSnapshots(), config, clock, NullLogger<BoardServer>.Instance, _entry, _maintenance, _updates);
        await _server.ApplyAsync(_config);
        _http.BaseAddress = new Uri($"http://127.0.0.1:{port}");
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _updates.Dispose();
        _database.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _http.Dispose();
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    [Fact]
    public async Task Page_and_info_are_served()
    {
        var page = await _http.GetStringAsync("/nhap");
        Assert.Contains("nhap.js", page);
        Assert.Contains(">Lưu<", page);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/assets/nhap.js")).StatusCode);
        var info = await _http.GetFromJsonAsync<JsonElement>("/api/nhap/info");
        Assert.True(info.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Wrong_pin_is_rejected_and_locks_after_five_tries()
    {
        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await _http.PostAsJsonAsync("/api/nhap/login", new { pin = "0000" })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _http.PostAsJsonAsync("/api/nhap/login", new { pin = "1234" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/nhap/context")).StatusCode);
    }

    [Fact]
    public async Task Line_leader_sees_only_their_line()
    {
        await LoginAsync("1234");
        var context = await _http.GetFromJsonAsync<JsonElement>("/api/nhap/context?line=Chuyền 3");
        Assert.Equal(["Chuyền 3"], context.GetProperty("lines").EnumerateArray().Select(l => l.GetString()));
        var line = context.GetProperty("line");
        Assert.Equal("883", line.GetProperty("plan").GetProperty("productCode").GetString());
        Assert.Equal(6, line.GetProperty("suggestedHour").GetInt32());
        Assert.Equal("13:30:00", line.GetProperty("hours")[5].GetProperty("start").GetString());

        var other = await _http.PostAsJsonAsync("/api/nhap/hourly", new { line = "Chuyền 1", hour = 1, quantity = 10 });
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Contains("không được nhập cho Chuyền 1", await ErrorAsync(other));
    }

    [Fact]
    public async Task Hourly_output_is_written_to_the_database()
    {
        await LoginAsync("1234");
        var job = await PostAsync("/api/nhap/hourly", new { line = "Chuyền 3", hour = 6, quantity = 182 });
        Assert.Equal("Done", (await WaitAsync(job)).GetProperty("status").GetString());

        Assert.Equal(182, Entry("Chuyền 3")!.Hours[5]);
        var jobs = await _http.GetFromJsonAsync<JsonElement>("/api/nhap/jobs");
        Assert.Equal("Sản lượng giờ 6 · 182", jobs[0].GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Unusually_large_number_is_rejected()
    {
        await LoginAsync("1234");
        var response = await _http.PostAsJsonAsync("/api/nhap/hourly", new { line = "Chuyền 3", hour = 6, quantity = 1900 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("lớn hơn 3 lần", await ErrorAsync(response));
    }

    [Fact]
    public async Task Plan_creates_the_row_for_a_line_without_one()
    {
        await LoginAsync("999999");
        var job = await PostAsync("/api/nhap/plan", new { line = "Chuyền 5", productCode = "883", shiftCode = "8H", hourlyTarget = 50 });
        Assert.Equal("Done", (await WaitAsync(job)).GetProperty("status").GetString());

        var entry = Entry("Chuyền 5")!;
        Assert.Equal("883", entry.ProductCode);
        Assert.Equal("8H", entry.ShiftCode);
        Assert.Equal(50, entry.HourlyTarget);
        Assert.Null(entry.Workers);

        // Số công nhân (để tính PPH) lưu cùng kế hoạch; gửi lại kế hoạch không kèm số người thì giữ số cũ.
        job = await PostAsync("/api/nhap/plan", new { line = "Chuyền 5", productCode = "883", shiftCode = "8H", hourlyTarget = 50, workers = 22 });
        Assert.Equal("Done", (await WaitAsync(job)).GetProperty("status").GetString());
        Assert.Equal(22, Entry("Chuyền 5")!.Workers);
        job = await PostAsync("/api/nhap/plan", new { line = "Chuyền 5", productCode = "883", shiftCode = "8H", hourlyTarget = 60 });
        Assert.Equal("Done", (await WaitAsync(job)).GetProperty("status").GetString());
        Assert.Equal(22, Entry("Chuyền 5")!.Workers);
        Assert.Equal(60, Entry("Chuyền 5")!.HourlyTarget);

        // Có PPH mục tiêu thì MT/giờ = PPH × số người, máy chủ tự tính (bỏ qua số trang gửi).
        job = await PostAsync("/api/nhap/plan", new { line = "Chuyền 5", productCode = "883", shiftCode = "8H", hourlyTarget = 1, workers = 20, pphTarget = 6.2 });
        Assert.Equal("Done", (await WaitAsync(job)).GetProperty("status").GetString());
        var withPph = Entry("Chuyền 5")!;
        Assert.Equal((6.2m, 20m, 124m), (withPph.PphTarget!.Value, withPph.Workers!.Value, withPph.HourlyTarget!.Value));
        // PPH mà không có số người thì báo lỗi.
        var bad = await _http.PostAsJsonAsync("/api/nhap/plan", new { line = "Chuyền 5", productCode = "883", shiftCode = "8H", hourlyTarget = 50, pphTarget = 6 });
        Assert.False(bad.IsSuccessStatusCode && (await bad.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("id", out _));
    }

    [Fact]
    public async Task Defect_with_photos_saves_images_and_row()
    {
        await LoginAsync("1234");
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Chuyền 3"), "line" },
            { new StringContent("Bung chỉ"), "defectType" },
            { new StringContent("4"), "quantity" },
            { new StringContent("vai trái"), "note" },
            { Jpeg(), "photos", "anh1.jpg" },
            { Jpeg(), "photos", "anh2.jpg" },
        };
        var response = await _http.PostAsync("/api/nhap/defect", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var job = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Done", (await WaitAsync(job)).GetProperty("status").GetString());

        var photos = Directory.GetFiles(Path.Combine(_folder, "images", "hang_loi")).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["chuyen3_20260930_134200_1.jpg", "chuyen3_20260930_134200_2.jpg"], photos);
        var defect = _database.Store.Load().Defects.MaxBy(d => d.Id)!;
        Assert.Equal("Bung chỉ", defect.DefectType);
        Assert.Equal(new TimeOnly(13, 42), defect.Time);
        Assert.Equal("chuyen3_20260930_134200_1.jpg; chuyen3_20260930_134200_2.jpg", defect.ImageFiles);
        Assert.Equal("vai trái", defect.Note);
        Assert.Contains(_database.Store.Audit(), a => a.User == "Tổ trưởng C3");
    }

    [Fact]
    public async Task Defect_with_large_video_saves_video_next_to_photo()
    {
        await LoginAsync("1234");
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Chuyền 3"), "line" },
            { new StringContent("Bung chỉ"), "defectType" },
            { new StringContent("2"), "quantity" },
            { Jpeg(), "photos", "anh1.jpg" },
            { Mp4(35 * 1024 * 1024), "photos", "VID_0001.MP4" },   // lớn hơn giới hạn 30 MB mặc định của máy chủ
        };
        var response = await _http.PostAsync("/api/nhap/defect", form);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var job = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Done", (await WaitAsync(job)).GetProperty("status").GetString());
        Assert.Contains("1 ảnh · 1 video", job.GetProperty("summary").GetString());

        var folder = Path.Combine(_folder, "images", "hang_loi");
        Assert.Equal("chuyen3_20260930_134200_1.jpg; chuyen3_20260930_134200_2.mp4", _database.Store.Load().Defects.MaxBy(d => d.Id)!.ImageFiles);
        Assert.Equal(35 * 1024 * 1024, new FileInfo(Path.Combine(folder, "chuyen3_20260930_134200_2.mp4")).Length);
    }

    [Fact]
    public async Task Bad_file_in_batch_removes_files_already_saved()
    {
        await LoginAsync("1234");
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Chuyền 3"), "line" },
            { new StringContent("Bung chỉ"), "defectType" },
            { new StringContent("1"), "quantity" },
            { Mp4(1024), "photos", "a.mp4" },
            { new ByteArrayContent("MZ not a video"u8.ToArray()), "photos", "b.mp4" },
        };
        var response = await _http.PostAsync("/api/nhap/defect", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Tệp 2 không phải ảnh", await ErrorAsync(response));
        var folder = Path.Combine(_folder, "images", "hang_loi");
        Assert.True(!Directory.Exists(folder) || Directory.GetFiles(folder).Length == 0);
    }

    [Fact]
    public async Task Non_image_upload_is_rejected()
    {
        await LoginAsync("1234");
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Chuyền 3"), "line" },
            { new StringContent("Bung chỉ"), "defectType" },
            { new StringContent("1"), "quantity" },
            { new ByteArrayContent("<script>"u8.ToArray()), "photos", "x.jpg" },
        };
        var response = await _http.PostAsync("/api/nhap/defect", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("không phải ảnh", await ErrorAsync(response));
    }

    [Fact]
    public async Task Hour_without_plan_today_uses_the_last_plan()
    {
        var line = _database.Store.Load().FindLine("Chuyền 3")!;
        // Hôm qua chạy 883 ca 11H30, hôm nay chưa có dòng.
        _database.Store.SavePlan(Today.AddDays(-1), line.Code, "883", "11H30", 185, "test");
        _database.Store.DeleteEntry(Today, line.Code, "test");
        await LoginAsync("1234");
        var context = await _http.GetFromJsonAsync<JsonElement>("/api/nhap/context?line=Chuyền 3");
        Assert.False(context.GetProperty("line").GetProperty("hasRow").GetBoolean());

        var job = await PostAsync("/api/nhap/hourly", new { line = "Chuyền 3", hour = 1, quantity = 150 });

        Assert.Equal("Done", job.GetProperty("status").GetString());
        var entry = Entry("Chuyền 3")!;
        Assert.Equal(150, entry.Hours[0]);
        Assert.Equal(("883", "11H30", 185m), (entry.ProductCode, entry.ShiftCode, entry.HourlyTarget));
    }

    [Fact]
    public async Task Removing_a_user_ends_their_session()
    {
        await LoginAsync("1234");
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/nhap/jobs")).StatusCode);
        _config.DataEntry.Users.RemoveAt(0);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/nhap/jobs")).StatusCode);
    }

    // ---------- Trang quản lý /quan-ly ----------

    [Fact]
    public async Task Admin_page_is_for_managers_only()
    {
        Assert.Contains("quanly.js", await _http.GetStringAsync("/quan-ly"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/quanly/catalog")).StatusCode);
        await LoginAsync("1234");
        var response = await _http.GetAsync("/api/quanly/catalog");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("không phải quản lý", await ErrorAsync(response));
    }

    [Fact]
    public async Task Manager_edits_an_earlier_day_and_it_is_audited()
    {
        await LoginAsync("999999");
        var day = Today.AddDays(-1);
        var hours = new decimal?[12];
        hours[0] = 80;
        hours[1] = 95;
        var result = await PostAsync("/api/quanly/entry", new
        {
            line = "Chuyền 1", date = day, productCode = "883", shiftCode = "8H", hourlyTarget = 100, hours,
            workers = 12, reason = (string?)null, downtimeMinutes = 15, status = (string?)null, note = "sửa sau", pphTarget = 7.5,
        });

        var row = result.GetProperty("lines").EnumerateArray().First(l => l.GetProperty("name").GetString() == "Chuyền 1");
        Assert.Equal(175, row.GetProperty("entry").GetProperty("actual").GetDecimal());
        // MT/giờ = PPH 7,5 × 12 người = 90 (thay cho 100 gửi lên), MT ngày = 90 × 8 giờ.
        Assert.Equal(720, row.GetProperty("entry").GetProperty("dailyTarget").GetDecimal());
        Assert.Equal(7.5m, row.GetProperty("entry").GetProperty("pphTarget").GetDecimal());
        Assert.Equal(7.5m, row.GetProperty("pphTarget").GetDecimal());
        var data = _database.Store.Load();
        var entry = DisplayCalculator.Entry(data, day, data.FindLine("Chuyền 1")!.Code)!;
        Assert.Equal((12m, 15m, "sửa sau"), (entry.Workers!.Value, entry.DowntimeMinutes!.Value, entry.Note));
        var audit = await _http.GetFromJsonAsync<JsonElement>("/api/quanly/audit");
        Assert.Equal("Quản lý", audit[0].GetProperty("user").GetString());
    }

    [Fact]
    public async Task Manager_with_a_short_pin_must_change_it_first()
    {
        await LoginAsync("8888");
        var response = await _http.GetAsync("/api/quanly/catalog");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("quá ngắn", await ErrorAsync(response));
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/quanly/export?date=2026-09-30")).StatusCode);
    }

    [Fact]
    public async Task Copy_plan_fills_lines_without_a_row()
    {
        await LoginAsync("999999");
        var result = await PostAsync("/api/quanly/copy-plan?date=2026-10-01", new { });
        var planned = result.GetProperty("lines").EnumerateArray().Count(l => l.TryGetProperty("entry", out _));
        Assert.Equal(_database.Store.Load().Entries.Count(e => e.Date == Today), planned);
    }

    [Fact]
    public async Task Manager_saves_catalogs_and_month_targets()
    {
        await LoginAsync("999999");
        var shifts = _database.Store.Load().Shifts
            .Select(s => new { code = s.Code, name = s.Name, periods = s.Periods.Select(p => $"{p.Start:HH\\:mm}-{p.End:HH\\:mm}").ToArray(), active = true })
            .ToList();
        // Ca đã có số liệu thì không xoá được (giờ ca của ngày cũ tính theo mã ca).
        var removed = await _http.PostAsJsonAsync("/api/quanly/shifts", shifts.Where(s => s.code != "8H"));
        Assert.Equal(HttpStatusCode.BadRequest, removed.StatusCode);
        Assert.Contains("Ngừng sử dụng", await ErrorAsync(removed));

        shifts.Add(new { code = "4H", name = (string?)null, periods = new[] { "07:30-11:30" }, active = true });
        var catalog = await PostAsync("/api/quanly/shifts", shifts);
        Assert.Contains("4H", catalog.GetProperty("shifts").EnumerateArray().Select(s => s.GetProperty("code").GetString()));

        var bad = await _http.PostAsJsonAsync("/api/quanly/shifts", new[] { new { code = "X", periods = new[] { "11:30-07:30" }, active = true } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var targets = await PostAsync("/api/quanly/targets", new { month = "2026-09-01", targets = new[] { new { productCode = "883", target = 50000, note = "" } } });
        Assert.Equal(50000, targets.GetProperty("targets")[0].GetProperty("target").GetDecimal());
        Assert.Single(_database.Store.Load().MonthTargets, t => t.Month == new DateOnly(2026, 9, 1));
    }

    [Fact]
    public async Task Month_targets_with_the_same_product_twice_are_refused_with_a_clear_message()
    {
        await LoginAsync("999999");
        await PostAsync("/api/quanly/targets", new { month = "2026-09-01", targets = new[] { new { productCode = "883", target = 50000, note = "" } } });

        var response = await _http.PostAsJsonAsync("/api/quanly/targets", new
        {
            month = "2026-09-01",
            targets = new[] { new { productCode = "883", target = 60000, note = "" }, new { productCode = "883", target = 70000, note = "" } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Trùng mã sản phẩm", await ErrorAsync(response));
        Assert.Equal(50000, Assert.Single(_database.Store.Load().MonthTargets, t => t.Month == new DateOnly(2026, 9, 1)).Target);
    }

    [Fact]
    public async Task Manager_downloads_excel_for_a_day()
    {
        await LoginAsync("999999");
        var response = await _http.GetAsync("/api/quanly/export?date=2026-09-30");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("SanLuong_2026-09-30.xlsx", response.Content.Headers.ContentDisposition!.FileName?.Trim('"'));
        using var workbook = new ClosedXML.Excel.XLWorkbook(await response.Content.ReadAsStreamAsync());
        Assert.True(workbook.Worksheet("NHAP_LIEU").Cell("A5").GetDateTime() == new DateTime(2026, 9, 30));
    }

    [Fact]
    public async Task Import_reads_then_replaces_after_confirmation()
    {
        await LoginAsync("999999");
        _database.Store.SaveLines([.. _database.Store.Load().Lines, new LineDef("X1", "Chuyền thử", Active: false)], "test");
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(await File.ReadAllBytesAsync(Path.Combine(RepoRoot(), "samples", "Theo_doi_san_luong_V20_mau.xlsx"))), "file", "V20.xlsx" },
        };
        var response = await _http.PostAsync("/api/quanly/import", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var preview = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, preview.GetProperty("mismatches").GetInt32());
        Assert.NotNull(_database.Store.Load().FindLine("X1"));   // chưa ghi

        await PostAsync("/api/quanly/import/" + preview.GetProperty("id").GetString(), new { });
        Assert.Null(_database.Store.Load().FindLine("X1"));
        Assert.False(Directory.Exists(Path.Combine(_folder, "images")));   // không lấy ảnh từ thư mục làm việc của máy chủ
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/quanly/import/" + preview.GetProperty("id").GetString(), new { })).StatusCode);
    }

    [Fact]
    public async Task Manager_adds_views_and_removes_defect_photos()
    {
        await LoginAsync("999999");
        var day = await PostAsync("/api/quanly/defect", new { id = 0, date = Today, time = "09:30", line = "Chuyền 3", defectType = "Bung chỉ", quantity = 2, note = "" });
        var id = day.GetProperty("defects").EnumerateArray().Last().GetProperty("id").GetInt64();

        using (var form = new MultipartFormDataContent { { Jpeg(), "photos", "anh1.jpg" }, { Jpeg(), "photos", "anh2.jpg" } })
        {
            var added = await _http.PostAsync($"/api/quanly/defect/{id}/photos", form);
            Assert.True(added.IsSuccessStatusCode, await added.Content.ReadAsStringAsync());
        }
        var files = _database.Store.Load().Defects.Single(d => d.Id == id).ImageFiles!.Split("; ");
        Assert.Equal(["chuyen3_20260930_134200_1.jpg", "chuyen3_20260930_134200_2.jpg"], files);
        var folder = Path.Combine(_folder, "images", "hang_loi");
        Assert.True(File.Exists(Path.Combine(folder, files[0])));

        var photo = await _http.GetAsync("/api/quanly/defect-photo?file=" + files[0]);
        Assert.Equal(HttpStatusCode.OK, photo.StatusCode);
        Assert.Equal("image/jpeg", photo.Content.Headers.ContentType!.MediaType);
        // Chỉ đọc được file trong images\hang_loi.
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/quanly/defect-photo?file=..%2Fsanluong.db")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/quanly/defect-photo?file=..")).StatusCode);

        // Tối đa 4 ảnh mỗi phiếu.
        using (var form = new MultipartFormDataContent { { Jpeg(), "photos", "a.jpg" }, { Jpeg(), "photos", "b.jpg" }, { Jpeg(), "photos", "c.jpg" } })
        {
            var tooMany = await _http.PostAsync($"/api/quanly/defect/{id}/photos", form);
            Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
            Assert.Contains("tối đa 4 ảnh", await ErrorAsync(tooMany));
        }

        var removed = await _http.DeleteAsync($"/api/quanly/defect/{id}/photos?file=" + files[0]);
        Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        Assert.Equal(files[1], _database.Store.Load().Defects.Single(d => d.Id == id).ImageFiles);
        Assert.False(File.Exists(Path.Combine(folder, files[0])));

        // Xoá phiếu thì xoá luôn ảnh của phiếu.
        Assert.True((await _http.DeleteAsync($"/api/quanly/defect/{id}")).IsSuccessStatusCode);
        Assert.False(File.Exists(Path.Combine(folder, files[1])));
    }

    [Fact]
    public async Task Manager_adds_and_streams_defect_video()
    {
        var token = await LoginAsync("999999");
        var day = await PostAsync("/api/quanly/defect", new { id = 0, date = Today, time = "09:30", line = "Chuyền 3", defectType = "Bung chỉ", quantity = 2, note = "" });
        var id = day.GetProperty("defects").EnumerateArray().Last().GetProperty("id").GetInt64();

        var mov = new byte[4096];
        ((byte[])[0, 0, 0, 0x14, .. "ftypqt  "u8]).CopyTo(mov, 0);
        using (var form = new MultipartFormDataContent { { new ByteArrayContent(mov), "photos", "IMG_0001.MOV" } })
        {
            var added = await _http.PostAsync($"/api/quanly/defect/{id}/photos", form);
            Assert.True(added.IsSuccessStatusCode, await added.Content.ReadAsStringAsync());
        }
        var file = _database.Store.Load().Defects.Single(d => d.Id == id).ImageFiles!;
        Assert.Equal("chuyen3_20260930_134200_1.mov", file);

        // Thẻ <video> không gửi header được: nhận mã phiên ở ?token= và trả từng đoạn (Range).
        using var player = new HttpClient { BaseAddress = _http.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await player.GetAsync("/api/quanly/defect-photo?file=" + file)).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/quanly/defect-photo?file={file}&token={Uri.EscapeDataString(token)}");
        request.Headers.Range = new RangeHeaderValue(0, 99);
        var part = await player.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal("video/quicktime", part.Content.Headers.ContentType!.MediaType);
        Assert.Equal(100, (await part.Content.ReadAsByteArrayAsync()).Length);
        // Mã phiên ở ?token= chỉ dùng được để xem ảnh/video.
        Assert.Equal(HttpStatusCode.Unauthorized, (await player.GetAsync($"/api/quanly/catalog?token={Uri.EscapeDataString(token)}")).StatusCode);

        Assert.True((await _http.DeleteAsync($"/api/quanly/defect/{id}/photos?file=" + file)).IsSuccessStatusCode);
        Assert.False(File.Exists(Path.Combine(_folder, "images", "hang_loi", file)));
    }

    [Fact]
    public async Task Defect_photo_needs_a_manager()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/quanly/defect-photo?file=x.jpg")).StatusCode);
        await LoginAsync("1234");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync("/api/quanly/defect-photo?file=x.jpg")).StatusCode);
    }

    private DayEntry? Entry(string line)
    {
        var data = _database.Store.Load();
        return DisplayCalculator.Entry(data, Today, data.FindLine(line)!.Code);
    }

    private static async Task<string> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;

    [Fact]
    public async Task Manager_adds_a_tv_video_and_it_reaches_the_tv()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _http.GetAsync("/api/quanly/videos")).StatusCode);
        var token = await LoginAsync("999999");
        var bad = await _http.PostAsJsonAsync("/api/quanly/video", new { id = 0, title = " ", enabled = true });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var saved = await PostAsync("/api/quanly/video", new
        {
            id = 0, title = "An toàn lao động", content = "Không để vải vụn gần ổ điện\nBiết vị trí bình chữa cháy", banner = "Diễn tập PCCC 15:30",
            bannerColor = "#15803D", bannerScroll = true, enabled = true, sound = false, screens = new[] { "1" }, layout = "B",
        });
        var id = saved.GetProperty("selected").GetInt64();

        // Không phải video thì từ chối, không để lại file.
        var notVideo = await _http.PostAsync($"/api/quanly/video/{id}/file", new ByteArrayContent("hello"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, notVideo.StatusCode);
        var folder = Path.Combine(_folder, "images", "video_tv");
        Assert.True(!Directory.Exists(folder) || Directory.GetFiles(folder).Length == 0);

        // Video lớn hơn giới hạn 30 MB mặc định của máy chủ, gửi nguyên file trong thân yêu cầu.
        var upload = await _http.PostAsync($"/api/quanly/video/{id}/file?duration=125.43", Mp4(40 * 1024 * 1024));
        Assert.True(upload.IsSuccessStatusCode, await upload.Content.ReadAsStringAsync());
        var video = _database.Store.Load().Videos.Single();
        Assert.Equal(("video_1_20260930_134200.mp4", 40L * 1024 * 1024, 125.4m, "B", "1"), (video.FileName, video.SizeBytes!.Value, video.DurationSeconds!.Value, video.Layout, video.Screens));
        Assert.True(File.Exists(Path.Combine(folder, video.FileName!)));

        var list = await _http.GetFromJsonAsync<JsonElement>("/api/quanly/videos");
        Assert.Equal("An toàn lao động", list.GetProperty("videos")[0].GetProperty("title").GetString());
        Assert.Contains(list.GetProperty("screens").EnumerateArray(), s => s.GetProperty("id").GetString() == "hdmi");
        var file = await _http.GetAsync($"/api/quanly/video-file?file={video.FileName}&token={token}");
        Assert.Equal("video/mp4", file.Content.Headers.ContentType!.MediaType);

        // Đổi file: file cũ bị xoá. Xoá video: xoá luôn file.
        await _http.PostAsync($"/api/quanly/video/{id}/file", Mp4(1024));
        Assert.Single(Directory.GetFiles(folder));
        var second = (await PostAsync("/api/quanly/video", new { id = 0, title = "5S", enabled = true })).GetProperty("selected").GetInt64();
        var moved = await PostAsync($"/api/quanly/video/{second}/move?delta=-1", new { });
        Assert.Equal("5S", moved.GetProperty("videos")[0].GetProperty("title").GetString());
        Assert.True((await _http.DeleteAsync($"/api/quanly/video/{id}")).IsSuccessStatusCode);
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Equal(["5S"], _database.Store.Load().Videos.Select(v => v.Title));
    }

    [Fact]
    public void Tv_video_items_skip_disabled_and_resolve_files()
    {
        var files = new Core.Processing.TvVideoFiles(() => Path.Combine(_folder, "images"));
        Directory.CreateDirectory(files.Folder!);
        File.WriteAllBytes(Path.Combine(files.Folder!, "a.mp4"), [0, 0, 0, 0x18]);
        var items = files.Items(
        [
            new TvVideo { Id = 1, Title = "A", FileName = "a.mp4", Content = " x \n\n y ", BannerColor = "red", Screens = " 1, HDMI ", Order = 1 },
            new TvVideo { Id = 2, Title = "Tắt", FileName = "a.mp4", Enabled = false },
            new TvVideo { Id = 3, Title = "Chưa có file" },
            new TvVideo { Id = 4, Title = "Mất file", FileName = "b.mp4", Order = 0 },
        ]);
        Assert.Equal([4, 1], items.Select(v => v.Id));
        var a = items[1];
        Assert.Equal(["x", "y"], a.Lines);
        Assert.Equal(["1", "hdmi"], a.Screens);
        Assert.Equal(TvVideoItem.DefaultBannerColor, a.BannerColor);
        Assert.NotNull(a.VideoPath);
        Assert.Null(items[0].VideoPath);
        Assert.True(a.ShowsOn(Today, "hdmi"));
        Assert.False(a.ShowsOn(Today, "2"));
    }

    private async Task<string> LoginAsync(string pin)
    {
        var response = await _http.PostAsJsonAsync("/api/nhap/login", new { pin });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var token = body.GetProperty("token").GetString()!;
        _http.DefaultRequestHeaders.Remove("X-Entry-Token");
        _http.DefaultRequestHeaders.Add("X-Entry-Token", token);
        return token;
    }

    /// <summary>Video MP4 giả: đầu file đúng hộp ftyp, phần sau là số 0.</summary>
    private static ByteArrayContent Mp4(int length)
    {
        var bytes = new byte[length];
        ((byte[])[0, 0, 0, 0x18, .. "ftypisom"u8]).CopyTo(bytes, 0);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        return content;
    }

    [Fact]
    public async Task Update_tab_is_for_managers_and_shows_new_version()
    {
        await LoginAsync("1234");
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync("/api/quanly/update")).StatusCode);

        await LoginAsync("999999");
        var status = await _http.GetFromJsonAsync<JsonElement>("/api/quanly/update");
        Assert.Equal("4.2.0", status.GetProperty("currentVersion").GetString());
        Assert.False(status.GetProperty("updateAvailable").GetBoolean());

        var check = await PostAsync("/api/quanly/update/check", new { });
        Assert.True(check.GetProperty("updateAvailable").GetBoolean());
        Assert.Equal("9.9.9", check.GetProperty("latest").GetProperty("version").GetString());
        Assert.Equal("Bản thử", check.GetProperty("latest").GetProperty("notes").GetString());
        Assert.Contains("Cập nhật", await _http.GetStringAsync("/quan-ly"));

        var install = await PostAsync("/api/quanly/update/install", new { });
        Assert.Equal("Downloading", install.GetProperty("stage").GetString());
    }

    private async Task<JsonElement> PostAsync(string path, object body)
    {
        var response = await _http.PostAsJsonAsync(path, body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> WaitAsync(JsonElement job, Func<string, bool>? until = null)
    {
        until ??= s => s is "Done" or "Failed";
        var id = job.GetProperty("id").GetString();
        for (var i = 0; i < 100; i++)
        {
            var jobs = await _http.GetFromJsonAsync<JsonElement>("/api/nhap/jobs");
            var found = jobs.EnumerateArray().First(j => j.GetProperty("id").GetString() == id);
            if (until(found.GetProperty("status").GetString()!))
                return found;
            await Task.Delay(50);
        }
        throw new TimeoutException("Phiếu chưa ghi xong");
    }

    private static ByteArrayContent Jpeg()
    {
        var content = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46]);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        return content;
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DisplayBoard.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Không tìm thấy thư mục gốc repo");
    }
}
