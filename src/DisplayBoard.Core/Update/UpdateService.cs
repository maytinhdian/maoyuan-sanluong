using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace DisplayBoard.Core.Update;

/// <summary>Đang làm gì với bản cập nhật.</summary>
public enum UpdateStage
{
    Idle,
    Checking,
    Downloading,
    Installing,
}

/// <summary>Một bản phát hành trên GitHub Releases có bộ cài Windows.</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Title, string Notes, DateTimeOffset? PublishedAt,
    string InstallerName, string InstallerUrl, long InstallerSize, string? Sha256, string PageUrl);

/// <summary>Trạng thái cập nhật hiện ở tab Cài đặt và trang /quan-ly.</summary>
public sealed record UpdateStatus(
    string CurrentVersion,
    UpdateStage Stage,
    ReleaseInfo? Latest,
    bool UpdateAvailable,
    DateTimeOffset? CheckedAt,
    int? DownloadPercent,
    string? Message,
    string? Error);

/// <summary>
/// Cập nhật phần mềm từ GitHub Releases (giống app chấm công): kiểm tra bản mới, tải bộ cài DisplayBoard-Setup-x.y.z.exe,
/// so mã SHA256, sao lưu dữ liệu rồi chạy bộ cài ở chế độ im lặng. Bộ cài đóng app, cài đè và mở lại app
/// (tham số /RESTARTAPP=1, xem tools/installer/DisplayBoard.iss). Dữ liệu (sanluong.db, cài đặt) không nằm trong thư mục cài nên giữ nguyên.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string Repository = "maytinhdian/maoyuan-sanluong";
    public const string InstallerPrefix = "DisplayBoard-Setup-";
    public const string ChecksumFile = "SHA256SUMS.txt";
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly ILogger<UpdateService> _logger;
    private readonly Func<string?> _backup;
    private readonly Action<string, string> _launch;
    private readonly string _downloadFolder;
    private readonly object _lock = new();
    private ITimer? _timer;
    private UpdateStatus _status;
    private string? _notifiedVersion;

    /// <param name="http">Gọi GitHub. Null = HttpClient mặc định.</param>
    /// <param name="backup">Sao lưu cơ sở dữ liệu trước khi cài, trả đường dẫn file sao lưu.</param>
    /// <param name="launch">Chạy bộ cài (đường dẫn, tham số). Null = chạy thật bằng Windows.</param>
    /// <param name="currentVersion">Bản đang chạy. Null = đọc từ file exe.</param>
    public UpdateService(TimeProvider time, ILogger<UpdateService> logger, Func<string?>? backup = null,
        HttpClient? http = null, Action<string, string>? launch = null, string? currentVersion = null, string? downloadFolder = null)
    {
        _time = time;
        _logger = logger;
        _backup = backup ?? (() => null);
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd("DisplayBoard-Updater");
        _launch = launch ?? LaunchInstaller;
        _downloadFolder = downloadFolder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayBoard", "updates");
        var version = currentVersion
            ?? (Assembly.GetEntryAssembly() ?? typeof(UpdateService).Assembly).GetName().Version?.ToString(3) ?? "0.0.0";
        _status = new UpdateStatus(version, UpdateStage.Idle, null, false, null, null, null, null);
    }

    public UpdateStatus Status
    {
        get { lock (_lock) return _status; }
    }

    /// <summary>Trạng thái đổi (đang tải %, tìm thấy bản mới...).</summary>
    public event EventHandler? Changed;

    /// <summary>Lần đầu thấy một bản mới (để báo ở khay hệ thống). Mỗi bản chỉ báo một lần.</summary>
    public event EventHandler<ReleaseInfo>? UpdateFound;

    /// <summary>Bộ cài đã chạy: app cần tự tắt để bộ cài cài đè.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Tự kiểm tra sau khi mở app 1 phút, sau đó mỗi 6 giờ. Chỉ kiểm tra và báo, không tự cài.</summary>
    public void Start() => _timer ??= _time.CreateTimer(_ => _ = CheckAsync(), null, TimeSpan.FromMinutes(1), CheckInterval);

    public async Task<UpdateStatus> CheckAsync(CancellationToken ct = default)
    {
        if (!TryBegin(UpdateStage.Checking, "Đang kiểm tra bản mới..."))
            return Status;
        try
        {
            var latest = await FetchLatestAsync(ct).ConfigureAwait(false);
            var current = Parse(Status.CurrentVersion) ?? new Version(0, 0, 0);
            var available = latest is not null && latest.Version > current;
            Set(s => s with
            {
                Stage = UpdateStage.Idle, Latest = latest, UpdateAvailable = available, CheckedAt = _time.GetUtcNow(),
                DownloadPercent = null, Error = null,
                Message = latest is null ? "Chưa có bản phát hành nào."
                    : available ? $"Có bản mới {latest.Version.ToString(3)}."
                    : "Đang dùng bản mới nhất.",
            });
            if (available && _notifiedVersion != latest!.Tag)
            {
                _notifiedVersion = latest.Tag;
                UpdateFound?.Invoke(this, latest);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Không kiểm tra được bản cập nhật");
            Fail("Không kết nối được GitHub để kiểm tra bản mới. Kiểm tra mạng Internet của máy chủ rồi thử lại.");
        }
        finally
        {
            // Bị huỷ giữa chừng (vd đóng trang /quan-ly): trả về Idle để lần kiểm tra / cài sau không bị chặn.
            ResetIf(UpdateStage.Checking);
        }
        return Status;
    }

    /// <summary>Tải bộ cài, kiểm tra SHA256, sao lưu dữ liệu rồi chạy bộ cài. Chạy nền; theo dõi qua <see cref="Status"/>.</summary>
    public async Task<UpdateStatus> InstallAsync(string? requestedBy = null, CancellationToken ct = default)
    {
        var release = Status.Latest;
        if (release is null || !Status.UpdateAvailable)
        {
            await CheckAsync(ct).ConfigureAwait(false);
            release = Status.Latest;
            if (release is null || !Status.UpdateAvailable)
                return Status;
        }
        if (!TryBegin(UpdateStage.Downloading, $"Đang tải bản {release.Version.ToString(3)}..."))
            return Status;
        try
        {
            _logger.LogInformation("Bắt đầu cập nhật lên {Version} (yêu cầu bởi {User})", release.Tag, requestedBy ?? "máy chủ");
            var file = await DownloadAsync(release, ct).ConfigureAwait(false);

            Set(s => s with { Stage = UpdateStage.Installing, DownloadPercent = 100, Message = "Đang sao lưu dữ liệu trước khi cài..." });
            var backup = _backup();
            if (backup is not null)
                _logger.LogInformation("Đã sao lưu trước khi cập nhật: {Path}", backup);

            Set(s => s with { Message = $"Đang cài bản {release.Version.ToString(3)}. App sẽ tự tắt rồi mở lại sau khoảng 1 phút." });
            _launch(file, InstallerArguments(AppContext.BaseDirectory));
            _logger.LogInformation("Đã chạy bộ cài {File}", file);
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Cập nhật lỗi");
            Fail(ex is UpdateException ? ex.Message : $"Cập nhật lỗi: {ex.Message}");
        }
        finally
        {
            ResetIf(UpdateStage.Downloading);
        }
        return Status;
    }

    /// <summary>Tham số chạy bộ cài Inno Setup im lặng, cài đè đúng chỗ cũ (cho mọi người hoặc chỉ người dùng này).</summary>
    public static string InstallerArguments(string appFolder)
    {
        var mode = IsPerMachine(appFolder) ? "/ALLUSERS" : "/CURRENTUSER";
        return $"/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS {mode} /RESTARTAPP=1";
    }

    private static bool IsPerMachine(string appFolder)
    {
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var path = Environment.GetFolderPath(root);
            if (path.Length > 0 && appFolder.StartsWith(path, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Bản phát hành mới nhất có bộ cài (bỏ bản nháp, bản thử).</summary>
    public async Task<ReleaseInfo?> FetchLatestAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=30");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var releases = await JsonSerializer.DeserializeAsync<List<GitHubRelease>>(stream, Json, ct).ConfigureAwait(false) ?? [];
        return releases.Select(ToRelease).OfType<ReleaseInfo>().MaxBy(r => r.Version);
    }

    private static ReleaseInfo? ToRelease(GitHubRelease r)
    {
        if (r.Draft || r.Prerelease || Parse(r.TagName) is not { } version)
            return null;
        var installer = r.Assets.FirstOrDefault(a => a.Name.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase)
                                                     && a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (installer is null)
            return null;
        var digest = installer.Digest is { } d && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? d[7..] : null;
        return new ReleaseInfo(version, r.TagName, r.Name is { Length: > 0 } n ? n : r.TagName, PlainNotes(r.Body), r.PublishedAt,
            installer.Name, installer.BrowserDownloadUrl, installer.Size, digest, r.HtmlUrl ?? "");
    }

    /// <summary>
    /// Ghi chú phát hành dễ đọc: bỏ ký hiệu Markdown (##, **, link PR), gạch đầu dòng thành "•", bỏ đoạn hướng dẫn tải bộ cài
    /// cố định mà bước Release thêm vào (các dòng **DisplayBoard-..., Lần đầu Windows..., Lần sau cập nhật...).
    /// </summary>
    private static readonly string[] Boilerplate = ["**DisplayBoard-", "Lần đầu Windows", "Lần sau cập nhật"];

    public static string PlainNotes(string? body)
    {
        var lines = new List<string>();
        foreach (var raw in (body ?? "").Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            // Dòng hướng dẫn cố định của bước Release (đứng trước ghi chú tự tạo từ PR): bỏ, giữ phần còn lại.
            if (Boilerplate.Any(b => line.StartsWith(b, StringComparison.OrdinalIgnoreCase)))
                continue;
            line = System.Text.RegularExpressions.Regex.Replace(line, @"^#+\s*", "");
            line = System.Text.RegularExpressions.Regex.Replace(line, @"\[([^\]]*)\]\([^)]*\)", "$1");
            line = System.Text.RegularExpressions.Regex.Replace(line, @" in https://github\.com/\S+/pull/\d+$", "");
            line = line.Replace("**", "").Replace("`", "");
            if (line.StartsWith("- ") || line.StartsWith("* "))
                line = "• " + line[2..];
            if (line.StartsWith("Full Changelog", StringComparison.OrdinalIgnoreCase))
                continue;
            lines.Add(line);
        }
        // Gộp nhiều dòng trống liền nhau (chỗ đoạn hướng dẫn vừa bỏ).
        return System.Text.RegularExpressions.Regex.Replace(string.Join('\n', lines), "\n{3,}", "\n\n").Trim();
    }

    public static Version? Parse(string? tag)
    {
        var text = tag?.Trim().TrimStart('v', 'V');
        return Version.TryParse(text, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;
    }

    private async Task<string> DownloadAsync(ReleaseInfo release, CancellationToken ct)
    {
        Directory.CreateDirectory(_downloadFolder);
        foreach (var old in Directory.GetFiles(_downloadFolder, InstallerPrefix + "*"))
            TryDelete(old);
        var path = Path.Combine(_downloadFolder, release.InstallerName);
        var partial = path + ".part";

        using (var response = await _http.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? release.InstallerSize;
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = File.Create(partial);
            var buffer = new byte[81920];
            long done = 0;
            var lastPercent = -1;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                var percent = total > 0 ? (int)Math.Min(99, done * 100 / total) : 0;
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    Set(s => s with { DownloadPercent = percent });
                }
            }
        }

        var expected = release.Sha256 ?? await ChecksumFromListAsync(release, ct).ConfigureAwait(false);
        string actual;
        await using (var file = File.OpenRead(partial))
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
        if (expected is null)
            _logger.LogWarning("Bản {Tag} không có mã SHA256 để so, vẫn cài", release.Tag);
        else if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(partial);
            throw new UpdateException("File tải về bị lỗi (mã kiểm tra SHA256 không khớp). Hãy bấm cập nhật lại.");
        }
        File.Move(partial, path, overwrite: true);
        return path;
    }

    /// <summary>Đọc mã SHA256 trong file SHA256SUMS.txt cùng bản phát hành (nếu có).</summary>
    private async Task<string?> ChecksumFromListAsync(ReleaseInfo release, CancellationToken ct)
    {
        var url = release.InstallerUrl[..(release.InstallerUrl.LastIndexOf('/') + 1)] + ChecksumFile;
        try
        {
            var text = await _http.GetStringAsync(url, ct).ConfigureAwait(false);
            return ParseChecksum(text, release.InstallerName);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    public static string? ParseChecksum(string text, string fileName) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(p => p.Length == 2 && string.Equals(p[1].TrimStart('*'), fileName, StringComparison.OrdinalIgnoreCase))
            .Select(p => p[0].ToLowerInvariant())
            .FirstOrDefault();

    private static void LaunchInstaller(string file, string arguments)
    {
        // ShellExecute để Windows hỏi quyền quản trị (UAC) khi app được cài cho mọi người trong Program Files.
        Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true });
    }

    private bool TryBegin(UpdateStage stage, string message)
    {
        lock (_lock)
        {
            if (_status.Stage != UpdateStage.Idle)
                return false;
            _status = _status with { Stage = stage, Message = message, Error = null, DownloadPercent = stage == UpdateStage.Downloading ? 0 : null };
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void ResetIf(UpdateStage stage)
    {
        bool changed;
        lock (_lock)
        {
            changed = _status.Stage == stage;
            if (changed)
                _status = _status with { Stage = UpdateStage.Idle, DownloadPercent = null, Message = "Đã huỷ." };
        }
        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Fail(string error) =>
        Set(s => s with { Stage = UpdateStage.Idle, DownloadPercent = null, Message = null, Error = error });

    private void Set(Func<UpdateStatus, UpdateStatus> change)
    {
        lock (_lock)
            _status = change(_status);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _http.Dispose();
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
        public string? Name { get; set; }
        public string? Body { get; set; }
        public bool Draft { get; set; }
        public bool Prerelease { get; set; }
        [JsonPropertyName("published_at")] public DateTimeOffset? PublishedAt { get; set; }
        [JsonPropertyName("html_url")] public string? HtmlUrl { get; set; }
        public List<GitHubAsset> Assets { get; set; } = [];
    }

    private sealed class GitHubAsset
    {
        public string Name { get; set; } = "";
        public long Size { get; set; }
        public string? Digest { get; set; }
        [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = "";
    }
}

public sealed class UpdateException(string message) : Exception(message);
