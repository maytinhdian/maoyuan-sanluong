using System.Net;
using System.Security.Cryptography;
using System.Text;
using DisplayBoard.Core.Update;
using Microsoft.Extensions.Logging.Abstractions;

namespace DisplayBoard.Tests;

public sealed class UpdateServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "db-update-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _installer = Encoding.UTF8.GetBytes("fake installer bytes");
    private readonly List<(string File, string Args)> _launched = [];
    private int _backups;

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Releases(string? digest = null, bool withSums = false) => $$"""
        [
          { "tag_name": "v4.3.0", "name": "Display Board 4.3.0", "body": "Trang cập nhật", "draft": false, "prerelease": false,
            "published_at": "2026-12-27T10:00:00Z", "html_url": "https://github.com/x/releases/tag/v4.3.0",
            "assets": [
              { "name": "DisplayBoard-4.3.0-win-x64.zip", "size": 5, "browser_download_url": "https://dl/v4.3.0/DisplayBoard-4.3.0-win-x64.zip" },
              { "name": "DisplayBoard-Setup-4.3.0.exe", "size": 20, {{(digest is null ? "" : $"\"digest\": \"sha256:{digest}\",")}}
                "browser_download_url": "https://dl/v4.3.0/DisplayBoard-Setup-4.3.0.exe" }
              {{(withSums ? ", { \"name\": \"SHA256SUMS.txt\", \"size\": 1, \"browser_download_url\": \"https://dl/v4.3.0/SHA256SUMS.txt\" }" : "")}}
            ] },
          { "tag_name": "v9.0.0", "draft": true, "prerelease": false, "assets": [ { "name": "DisplayBoard-Setup-9.0.0.exe", "size": 1, "browser_download_url": "https://dl/9" } ] },
          { "tag_name": "v5.0.0-beta", "draft": false, "prerelease": true, "assets": [ { "name": "DisplayBoard-Setup-5.0.0.exe", "size": 1, "browser_download_url": "https://dl/5" } ] },
          { "tag_name": "v4.4.0", "draft": false, "prerelease": false, "assets": [ { "name": "notes.txt", "size": 1, "browser_download_url": "https://dl/n" } ] },
          { "tag_name": "v4.2.0", "draft": false, "prerelease": false, "assets": [ { "name": "DisplayBoard-Setup-4.2.0.exe", "size": 1, "browser_download_url": "https://dl/4.2" } ] }
        ]
        """;

    private UpdateService Create(string releasesJson, string current = "4.2.0", string? sums = null) =>
        new(TimeProvider.System, NullLogger<UpdateService>.Instance,
            backup: () => { _backups++; return "backup.db"; },
            http: new HttpClient(new FakeHandler(url => url switch
            {
                _ when url.Contains("api.github.com") => Ok(Encoding.UTF8.GetBytes(releasesJson)),
                _ when url.EndsWith("SHA256SUMS.txt") => sums is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Ok(Encoding.UTF8.GetBytes(sums)),
                _ when url.EndsWith(".exe") => Ok(_installer),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            })),
            launch: (file, args) => _launched.Add((file, args)),
            currentVersion: current, downloadFolder: _folder);

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    [Fact]
    public async Task Check_picks_newest_published_release_with_installer()
    {
        using var updates = Create(Releases());
        ReleaseInfo? found = null;
        updates.UpdateFound += (_, r) => found = r;

        var status = await updates.CheckAsync();

        Assert.True(status.UpdateAvailable);
        Assert.Equal("4.3.0", status.Latest!.Version.ToString(3));
        Assert.Equal("Trang cập nhật", status.Latest.Notes);
        Assert.Equal("DisplayBoard-Setup-4.3.0.exe", status.Latest.InstallerName);
        Assert.NotNull(found);
        Assert.Null(status.Error);
    }

    [Fact]
    public async Task Check_reports_up_to_date()
    {
        using var updates = Create(Releases(), current: "4.3.0");
        var status = await updates.CheckAsync();
        Assert.False(status.UpdateAvailable);
        Assert.Equal("Đang dùng bản mới nhất.", status.Message);
    }

    [Fact]
    public async Task Install_verifies_digest_backs_up_and_launches_silent_installer()
    {
        using var updates = Create(Releases(digest: Sha(_installer)));
        var exited = false;
        updates.ExitRequested += (_, _) => exited = true;

        var status = await updates.InstallAsync("test");

        Assert.Null(status.Error);
        Assert.Equal(1, _backups);
        var (file, args) = Assert.Single(_launched);
        Assert.Equal(_installer, File.ReadAllBytes(file));
        Assert.Contains("/SILENT", args);
        Assert.Contains("/RESTARTAPP=1", args);
        Assert.True(exited);
    }

    [Fact]
    public async Task Install_uses_checksum_file_when_asset_has_no_digest()
    {
        using var updates = Create(Releases(withSums: true), sums: $"{Sha(_installer)}  DisplayBoard-Setup-4.3.0.exe\n{new string('0', 64)}  DisplayBoard-4.3.0-win-x64.zip\n");
        var status = await updates.InstallAsync();
        Assert.Null(status.Error);
        Assert.Single(_launched);
    }

    [Fact]
    public async Task Install_refuses_file_with_wrong_checksum()
    {
        using var updates = Create(Releases(digest: new string('a', 64)));

        var status = await updates.InstallAsync();

        Assert.Contains("SHA256", status.Error);
        Assert.Empty(_launched);
        Assert.Equal(0, _backups);
        Assert.Equal(UpdateStage.Idle, status.Stage);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Canceled_check_does_not_block_later_checks()
    {
        using var cts = new CancellationTokenSource();
        var cancelOnce = true;
        using var updates = new UpdateService(TimeProvider.System, NullLogger<UpdateService>.Instance,
            http: new HttpClient(new FakeHandler(_ =>
            {
                if (cancelOnce) { cancelOnce = false; cts.Cancel(); throw new OperationCanceledException(cts.Token); }
                return Ok(Encoding.UTF8.GetBytes(Releases()));
            })), currentVersion: "4.2.0", downloadFolder: _folder);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updates.CheckAsync(cts.Token));
        Assert.Equal(UpdateStage.Idle, updates.Status.Stage);

        var status = await updates.CheckAsync();
        Assert.True(status.UpdateAvailable);
    }

    [Fact]
    public async Task Network_error_is_reported_not_thrown()
    {
        using var updates = new UpdateService(TimeProvider.System, NullLogger<UpdateService>.Instance,
            http: new HttpClient(new FakeHandler(_ => throw new HttpRequestException("offline"))), currentVersion: "4.2.0", downloadFolder: _folder);
        var status = await updates.CheckAsync();
        Assert.False(status.UpdateAvailable);
        Assert.Contains("GitHub", status.Error);
    }

    [Fact]
    public void Release_notes_are_plain_text_without_installer_boilerplate()
    {
        var body = "## Có gì mới\n- Trang **Cập nhật** by @x in https://github.com/a/b/pull/22\n\n**DisplayBoard-Setup-4.3.0.exe**: bộ cài\nLần đầu Windows...";
        Assert.Equal("Có gì mới\n• Trang Cập nhật by @x", UpdateService.PlainNotes(body));

        // Bản phát hành không nhập notes: hướng dẫn cố định đứng trước, ghi chú tự tạo từ PR ở sau vẫn phải giữ.
        var generated = "**DisplayBoard-Setup-4.3.0.exe**: bộ cài\n**DisplayBoard-4.3.0-win-x64.zip**: bản chạy ngay\n\nLần đầu Windows có thể hiện...\nLần sau cập nhật ngay trong app\n## What's Changed\n* 4.3.0: trang Cập nhật by @a in https://github.com/x/y/pull/22\n\n**Full Changelog**: https://github.com/x/y/compare/v4.2.0...v4.3.0";
        Assert.Equal("What's Changed\n• 4.3.0: trang Cập nhật by @a", UpdateService.PlainNotes(generated));
    }

    [Theory]
    [InlineData("v4.2.0", "4.2.0")]
    [InlineData("4.10.1", "4.10.1")]
    [InlineData("v4.3", "4.3.0")]
    public void Parses_tags(string tag, string expected) => Assert.Equal(expected, UpdateService.Parse(tag)!.ToString(3));

    [Fact]
    public void Installer_arguments_keep_install_mode()
    {
        Assert.Contains("/CURRENTUSER", UpdateService.InstallerArguments(Path.Combine(_folder, "app")));
    }

    private sealed class FakeHandler(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request.RequestUri!.ToString()));
    }
}
