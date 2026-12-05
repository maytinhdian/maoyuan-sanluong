using DisplayBoard.Core.Data;
using DisplayBoard.Core.Entry;
using DisplayBoard.Core.Models;

namespace DisplayBoard.Core.Processing;

/// <summary>
/// File video của cảnh Video trên TV: images\video_tv trong thư mục dữ liệu (tách khỏi ảnh/video hàng lỗi).
/// Nhận dạng video theo nội dung file, không tin đuôi file người gửi đặt.
/// </summary>
public sealed class TvVideoFiles(Func<string?> imagesFolder)
{
    public const string FolderName = "video_tv";

    /// <summary>Video quảng bá/huấn luyện thường dài hơn video hàng lỗi nên cho tới 300 MB.</summary>
    public const long MaxBytes = 300L * 1024 * 1024;

    public string? Folder => imagesFolder() is { Length: > 0 } images ? Path.Combine(images, FolderName) : null;

    /// <summary>Đường dẫn file theo tên đã lưu; chỉ nhận tên file trần (không thư mục, không ".."). Không có file thì null.</summary>
    public string? PathOf(string? file)
    {
        if (!IsPlainFileName(file) || Folder is not { } folder)
            return null;
        var path = Path.Combine(folder, file!);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Lưu video tải lên cho video #<paramref name="id"/>, trả về tên file. Không phải video hoặc quá lớn thì báo lỗi và không để lại file.</summary>
    public async Task<string> SaveAsync(long id, Stream input, DateTime now, CancellationToken ct = default)
    {
        var folder = Folder ?? throw new EntryException("Chưa có thư mục dữ liệu để lưu video.");
        Directory.CreateDirectory(folder);
        var header = new byte[DefectMedia.HeaderLength];
        var headerLength = await input.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        var ext = DefectMedia.VideoExtension(header.AsSpan(0, headerLength))
            ?? throw new EntryException("Tệp không phải video (MP4, MOV, WebM, MKV, AVI).");
        var baseName = $"video_{id}_{now:yyyyMMdd_HHmmss}";
        var name = baseName + ext;
        for (var n = 2; File.Exists(Path.Combine(folder, name)); n++)
            name = $"{baseName}-{n}{ext}";
        var path = Path.Combine(folder, name);
        var tooBig = $"Video lớn quá {MaxBytes / 1024 / 1024} MB.";
        try
        {
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await output.WriteAsync(header.AsMemory(0, headerLength), ct).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = headerLength;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > MaxBytes)
                    throw new EntryException(tooBig);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        return name;
    }

    /// <summary>Xoá file video (đổi file khác, xoá video). Lỗi xoá file thì bỏ qua: chỉ còn file thừa trong thư mục.</summary>
    public void Delete(string? file)
    {
        if (PathOf(file) is not { } path)
            return;
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Video đang bật, theo thứ tự phát, để đưa lên TV.</summary>
    public IReadOnlyList<TvVideoItem> Items(IEnumerable<TvVideo> videos) =>
        videos.Where(v => v.Enabled && v.FileName is not null).OrderBy(v => v.Order).ThenBy(v => v.Id).Select(v => new TvVideoItem
        {
            Id = v.Id,
            Title = v.Title,
            Lines = (v.Content ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            Banner = string.IsNullOrWhiteSpace(v.Banner) ? null : v.Banner.Trim(),
            BannerColor = IsColor(v.BannerColor) ? v.BannerColor!.Trim() : TvVideoItem.DefaultBannerColor,
            BannerScroll = v.BannerScroll,
            FileName = v.FileName,
            VideoPath = PathOf(v.FileName),
            DurationSeconds = v.DurationSeconds is > 0 ? (double)v.DurationSeconds.Value : null,
            From = v.From,
            To = v.To,
            MaxSeconds = v.MaxSeconds is > 0 ? v.MaxSeconds : null,
            Sound = v.Sound,
            Screens = ParseScreens(v.Screens),
            Layout = TvVideoLayouts.Normalize(v.Layout),
        }).ToList();

    /// <summary>"1, 3,hdmi" → ["1", "3", "hdmi"]. Rỗng = mọi TV.</summary>
    public static IReadOnlyList<string> ParseScreens(string? screens) =>
        (screens ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.ToLowerInvariant()).Distinct().ToList();

    public static bool IsColor(string? color) =>
        color is not null && System.Text.RegularExpressions.Regex.IsMatch(color.Trim(), "^#[0-9a-fA-F]{6}$");

    private static bool IsPlainFileName(string? file) =>
        !string.IsNullOrWhiteSpace(file) && file.Trim() == file && file != "." && file != ".."
        && Path.GetFileName(file) == file && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && file.IndexOfAny(['/', '\\', ':']) < 0;
}
