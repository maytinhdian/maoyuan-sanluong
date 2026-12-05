using DisplayBoard.Core.Display;
using DisplayBoard.Core.Models;
using Microsoft.Extensions.Time.Testing;

namespace DisplayBoard.Tests;

public class PlaylistRotatorTests
{
    private static DisplayDataSnapshot Snapshot(int products = 3, bool notices = false, bool month = false)
    {
        var list = Enumerable.Range(1, products)
            .Select(i => new ProductDaily
            {
                Line = $"Chuyền {i}", ProductCode = $"P{i}", DisplayName = $"P{i}", Color = "#fff",
                DailyTarget = 100, DailyActual = 100, HasActual = true, DailyRate = 100, DailyStatus = ProgressStatus.Met,
                MonthTarget = month ? 1000 : null, Rank = i,
            })
            .ToList();
        var empty = DisplayDataSnapshot.Empty(DateTimeOffset.Now);
        return empty with
        {
            Products = list,
            Notices = notices ? [new Notice("T", "N", null, 1)] : [],
        };
    }

    private static List<PlaylistItem> Playlist(params string[] ids) => ids.Select(id => new PlaylistItem { ViewId = id }).ToList();

    [Fact]
    public void Rotates_in_order_with_configured_duration()
    {
        var time = new FakeTimeProvider();
        var snapshot = Snapshot();
        using var rotator = new PlaylistRotator(ViewCatalog.CreateDefault(), () => snapshot, time);
        var playlist = Playlist(ViewIds.Overview, ViewIds.Ranking);
        playlist[1].Seconds = 5;

        rotator.Start(playlist, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60));
        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);

        time.Advance(TimeSpan.FromSeconds(14));
        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ViewIds.Ranking, rotator.CurrentViewId);
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);
    }

    [Fact]
    public void Skips_views_without_content()
    {
        var time = new FakeTimeProvider();
        var snapshot = Snapshot(notices: false, month: false);
        using var rotator = new PlaylistRotator(ViewCatalog.CreateDefault(), () => snapshot, time);
        var seen = new List<string>();
        rotator.ViewChanged += (_, id) => seen.Add(id);

        rotator.Start(Playlist(ViewIds.Ranking, ViewIds.Notice, ViewIds.MonthProgress, ViewIds.Overview), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60));
        time.Advance(TimeSpan.FromSeconds(15));
        time.Advance(TimeSpan.FromSeconds(15));

        Assert.Equal([ViewIds.Ranking, ViewIds.Overview, ViewIds.Ranking], seen);
    }

    [Fact]
    public void Falls_back_to_overview_when_nothing_has_content()
    {
        var time = new FakeTimeProvider();
        var snapshot = Snapshot(products: 0);
        using var rotator = new PlaylistRotator(ViewCatalog.CreateDefault(), () => snapshot, time);

        rotator.Start(Playlist(ViewIds.Notice, ViewIds.MonthProgress), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60));

        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);
    }

    [Fact]
    public void Paged_view_stays_until_all_pages_shown_capped_by_max()
    {
        var time = new FakeTimeProvider();
        var snapshot = Snapshot(products: 25); // 3 trang × 8 giây = 24 giây
        using var rotator = new PlaylistRotator(ViewCatalog.CreateDefault(), () => snapshot, time);

        rotator.Start(Playlist(ViewIds.Detail, ViewIds.Overview), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(20));

        time.Advance(TimeSpan.FromSeconds(19));
        Assert.Equal(ViewIds.Detail, rotator.CurrentViewId);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);
    }

    [Fact]
    public void Single_item_playlist_recovers_when_data_appears()
    {
        var time = new FakeTimeProvider();
        var snapshot = Snapshot(notices: false);
        using var rotator = new PlaylistRotator(ViewCatalog.CreateDefault(), () => snapshot, time);

        rotator.Start(Playlist(ViewIds.Notice), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60));
        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);

        snapshot = Snapshot(notices: true);
        time.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(ViewIds.Notice, rotator.CurrentViewId);
    }

    [Fact]
    public void Video_scene_plays_one_video_per_round_for_its_length()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 4, 8, 0, 0, TimeSpan.Zero));
        var snapshot = Snapshot() with
        {
            TvVideos =
            [
                new TvVideoItem { Id = 1, Title = "PCCC", VideoPath = "a.mp4", DurationSeconds = 30 },
                new TvVideoItem { Id = 2, Title = "5S", VideoPath = "b.mp4", MaxSeconds = 20 },
                // Hết hạn, chỉ TV 3, hoặc mất file: không phát trên màn hình máy chủ.
                new TvVideoItem { Id = 3, Title = "Cũ", VideoPath = "c.mp4", To = new DateOnly(2026, 12, 3) },
                new TvVideoItem { Id = 4, Title = "TV3", VideoPath = "d.mp4", Screens = ["3"] },
                new TvVideoItem { Id = 5, Title = "Mất file", VideoPath = null },
            ],
        };
        var views = ViewCatalog.CreateDefault().Select(v => v.Id == ViewIds.Video ? new VideoViewDefinition(time) : v).ToList();
        using var rotator = new PlaylistRotator(views, () => snapshot, time);
        var rounds = new List<(string, int)>();
        rotator.Advanced += (_, e) => rounds.Add(e);

        // Số giây cấu hình (5) và giới hạn trang (60) không áp dụng: phát theo độ dài video.
        var playlist = Playlist(ViewIds.Video, ViewIds.Overview);
        playlist[0].Seconds = 5;
        rotator.Start(playlist, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(25));
        Assert.Equal(1, VideoViewDefinition.Pick(snapshot, new DateOnly(2026, 12, 4), rotator.CurrentRound)!.Id);
        time.Advance(TimeSpan.FromSeconds(39));
        Assert.Equal(ViewIds.Video, rotator.CurrentViewId);
        time.Advance(TimeSpan.FromSeconds(1));   // 30 giây video + 10 giây dự phòng
        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);
        time.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal((ViewIds.Video, 1), (rotator.CurrentViewId, rotator.CurrentRound));
        Assert.Equal(2, VideoViewDefinition.Pick(snapshot, new DateOnly(2026, 12, 4), 1)!.Id);
        time.Advance(TimeSpan.FromSeconds(20));  // tối đa 20 giây
        Assert.Equal(ViewIds.Overview, rotator.CurrentViewId);
        Assert.Equal([(ViewIds.Video, 0), (ViewIds.Overview, 0), (ViewIds.Video, 1), (ViewIds.Overview, 1)], rounds);
        Assert.Equal([1, 2], VideoViewDefinition.Playable(snapshot, new DateOnly(2026, 12, 4)).Select(v => v.Id));
        Assert.Equal([1, 2, 4], VideoViewDefinition.Playable(snapshot, new DateOnly(2026, 12, 4), "3").Select(v => v.Id));
    }

    [Fact]
    public void Video_scene_is_skipped_without_videos()
    {
        var time = new FakeTimeProvider();
        var snapshot = Snapshot();
        using var rotator = new PlaylistRotator(ViewCatalog.CreateDefault(), () => snapshot, time);
        rotator.Start(Playlist(ViewIds.Video, ViewIds.Ranking), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60));
        Assert.Equal(ViewIds.Ranking, rotator.CurrentViewId);
    }
}
