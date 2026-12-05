using CommunityToolkit.Mvvm.ComponentModel;
using DisplayBoard.Core.Display;
using DisplayBoard.Core.Models;

namespace DisplayBoard.App.ViewModels.Displays;

/// <summary>
/// Cảnh Video (tab Quản lý video ở /quan-ly). Mỗi lượt vòng xoay phát một video (lượt n → video thứ n trong danh sách hôm nay),
/// hết video thì báo <see cref="Finished"/> để chuyển cảnh ngay. Bố cục A: video + khung nội dung; B: video toàn màn, chữ đè lên.
/// </summary>
public sealed partial class VideoViewModel(ClockViewModel clock) : DisplayViewModelBase(clock)
{
    private DisplayDataSnapshot? _snapshot;
    private TvVideoItem? _current;
    private int _round;

    public override string ViewId => ViewIds.Video;
    public override string Title => VideoTitle;
    public override string IconKind => "play";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Title))] private string _videoTitle = "VIDEO";
    [ObservableProperty] private Uri? _videoUri;
    [ObservableProperty] private bool _isMuted = true;
    [ObservableProperty] private bool _isFullLayout;
    [ObservableProperty] private IReadOnlyList<string> _lines = [];
    [ObservableProperty] private string? _joinedLines;
    [ObservableProperty] private bool _hasLines;
    [ObservableProperty] private string? _banner;
    [ObservableProperty] private string _bannerColor = TvVideoItem.DefaultBannerColor;
    [ObservableProperty] private bool _bannerScroll;
    [ObservableProperty] private string? _missingText;

    /// <summary>Cần phát lại từ đầu (video mới hoặc lượt mới của cùng video).</summary>
    public event EventHandler? RestartRequested;

    /// <summary>Video đã phát hết (hoặc không phát được): vòng xoay chuyển cảnh.</summary>
    public event EventHandler? Finished;

    /// <summary>
    /// Lượt chiếu mới của cảnh: chọn video theo lượt và phát từ đầu. <paramref name="force"/> = false thì bỏ qua khi vẫn là lượt đang phát
    /// (cùng một lượt có thể được báo hai lần lúc bắt đầu vòng xoay).
    /// </summary>
    public void ShowRound(int round, bool force = true)
    {
        if (!force && round == _round && _current is not null)
            return;
        _round = round;
        Show(_snapshot is null ? null : VideoViewDefinition.Pick(_snapshot, Today(), round), restart: true);
    }

    protected override void OnUpdate(DisplayDataSnapshot snapshot)
    {
        DataDateNote = null; // video không thuộc ngày số liệu nào
        _snapshot = snapshot;
        // Dữ liệu mới: giữ video đang phát (chỉ cập nhật chữ), không phát lại từ đầu.
        var same = _current is null ? null : snapshot.TvVideos.FirstOrDefault(v => v.Id == _current.Id && v.VideoPath == _current.VideoPath);
        if (same is not null)
            Show(same, restart: false);
        else if (_current is null)
            Show(VideoViewDefinition.Pick(snapshot, Today(), _round), restart: true);
    }

    public void OnEnded() => Finished?.Invoke(this, EventArgs.Empty);

    private void Show(TvVideoItem? video, bool restart)
    {
        _current = video;
        VideoTitle = video is null ? "VIDEO" : video.Title.ToUpperInvariant();
        IsFullLayout = video?.Layout == "B";
        Lines = video?.Lines ?? [];
        JoinedLines = Lines.Count == 0 ? null : string.Join(" · ", Lines);
        HasLines = Lines.Count > 0;
        Banner = video?.Banner;
        BannerColor = video?.BannerColor ?? TvVideoItem.DefaultBannerColor;
        BannerScroll = video?.BannerScroll ?? false;
        IsMuted = video?.Sound != true;
        MissingText = video is null ? "Chưa có video để phát" : null;
        if (restart)
        {
            VideoUri = video?.VideoPath is { } path ? new Uri(path) : null;
            RestartRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Now);
}
