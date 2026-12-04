using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using DisplayBoard.App.ViewModels.Displays;

namespace DisplayBoard.App.Views.Displays;

/// <summary>Phát video của <see cref="VideoViewModel"/>; đổi bố cục A/B và chạy chữ banner ở đây cho gọn XAML.</summary>
public partial class VideoView : UserControl
{
    private VideoViewModel? _vm;
    /// <summary>Tăng mỗi lần phát lại: lỗi của video trước báo muộn thì không chuyển cảnh nhầm video sau.</summary>
    private int _playback;

    public VideoView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as VideoViewModel);
        Loaded += (_, _) => { ApplyLayout(); Restart(); };
        Unloaded += (_, _) => { _playback++; Media.Stop(); };
    }

    private void Attach(VideoViewModel? vm)
    {
        if (_vm is not null)
        {
            _vm.RestartRequested -= OnRestart;
            _vm.PropertyChanged -= OnChanged;
        }
        _vm = vm;
        if (vm is null)
            return;
        vm.RestartRequested += OnRestart;
        vm.PropertyChanged += OnChanged;
        ApplyLayout();
        Restart();
    }

    private void OnRestart(object? sender, EventArgs e) => Dispatcher.BeginInvoke(Restart);

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VideoViewModel.IsFullLayout) or nameof(VideoViewModel.HasLines) or nameof(VideoViewModel.Banner)
            or nameof(VideoViewModel.BannerScroll))
            ApplyLayout();
    }

    private void Restart()
    {
        if (_vm is null || !IsLoaded)
            return;
        _playback++;
        VideoError.Visibility = Visibility.Collapsed;
        Media.Visibility = Visibility.Visible;
        Media.Stop();
        Media.Source = _vm.VideoUri;
        if (_vm.VideoUri is null)
            return;
        Media.Position = TimeSpan.Zero;
        Media.Play();
    }

    private void ApplyLayout()
    {
        if (_vm is null)
            return;
        var full = _vm.IsFullLayout;
        var hasBanner = !string.IsNullOrEmpty(_vm.Banner);
        Header.Visibility = full ? Visibility.Collapsed : Visibility.Visible;
        FullTop.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
        FullLines.Visibility = full && _vm.HasLines ? Visibility.Visible : Visibility.Collapsed;
        FullLines.Margin = new Thickness(48, 0, 0, hasBanner ? 150 : 48);
        Side.Visibility = !full && _vm.HasLines ? Visibility.Visible : Visibility.Collapsed;
        // B: video phủ cả màn (cả hàng tiêu đề và banner), không viền.
        Grid.SetRow(Main, full ? 0 : 1);
        Grid.SetRowSpan(Main, full ? 3 : 1);
        Main.Margin = full ? new Thickness(0) : new Thickness(40, 28, 40, hasBanner ? 22 : 28);
        VideoBox.BorderThickness = new Thickness(full ? 0 : 2);
        VideoBox.CornerRadius = new CornerRadius(full ? 0 : 14);
        BannerBox.Height = full ? 110 : 100;
        BannerBox.Margin = full ? new Thickness(0) : new Thickness(40, 0, 40, 28);
        BannerBox.CornerRadius = new CornerRadius(full ? 0 : 12);
        AnimateBanner();
    }

    private void Banner_SizeChanged(object sender, SizeChangedEventArgs e) => AnimateBanner();

    /// <summary>Chữ chạy: từ mép phải trôi sang trái hết chữ rồi lặp lại. Không chạy: chữ đứng yên, dài quá thì "…".</summary>
    private void AnimateBanner()
    {
        BannerShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        BannerShift.X = 0;
        var width = BannerCanvas.ActualWidth;
        Canvas.SetTop(BannerText, Math.Max(0, (BannerCanvas.ActualHeight - BannerText.ActualHeight) / 2));
        if (_vm is null || !_vm.BannerScroll || width <= 0)
        {
            BannerText.MaxWidth = width > 0 ? width : double.PositiveInfinity;
            return;
        }
        BannerText.MaxWidth = double.PositiveInfinity;
        BannerText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var text = BannerText.DesiredSize.Width;
        var seconds = Math.Max(12, (_vm.Banner?.Length ?? 0) * 0.28 + 8);
        BannerShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(width, -text, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever });
    }

    private void Media_Ended(object sender, RoutedEventArgs e) => _vm?.OnEnded();

    // Windows thiếu bộ giải mã (vd. HEVC, WebM trên máy cũ): báo trên màn rồi chuyển cảnh sau 5 giây.
    private async void Media_Failed(object sender, ExceptionRoutedEventArgs e)
    {
        Media.Visibility = Visibility.Collapsed;
        VideoError.Visibility = Visibility.Visible;
        var vm = _vm;
        var playback = _playback;
        await Task.Delay(TimeSpan.FromSeconds(5));
        if (vm is not null && ReferenceEquals(vm, _vm) && playback == _playback && IsLoaded)
            vm.OnEnded();
    }
}
