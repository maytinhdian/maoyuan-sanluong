using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DisplayBoard.Core.Update;

namespace DisplayBoard.App.ViewModels;

/// <summary>Tab "Cập nhật" trong app: bản đang chạy, bản mới trên GitHub, tải và cài.</summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly UpdateService _updates;

    public UpdateViewModel(UpdateService updates)
    {
        _updates = updates;
        _updates.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        Refresh();
    }

    public string CurrentVersion => _updates.Status.CurrentVersion;

    [ObservableProperty] private string _latestText = "Chưa kiểm tra";
    [ObservableProperty] private string _checkedText = "Chưa kiểm tra";
    [ObservableProperty] private string? _message;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private int? _percent;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _updateAvailable;
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private string _installText = "Tải và cài bản mới";

    [RelayCommand]
    private Task CheckAsync() => _updates.CheckAsync();

    [RelayCommand]
    private void Install()
    {
        if (_updates.Status.Latest is not { } latest)
            return;
        if (MessageBox.Show(
                $"Cài bản {latest.Version.ToString(3)}?\n\nApp sẽ sao lưu dữ liệu, tự tắt, cài đè rồi mở lại (khoảng 1 phút). TV tạm mất kết nối trong lúc này. Dữ liệu và cài đặt giữ nguyên.",
                "Cập nhật phần mềm", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _ = _updates.InstallAsync("máy chủ");
    }

    [RelayCommand]
    private void OpenReleasePage()
    {
        var url = _updates.Status.Latest?.PageUrl is { Length: > 0 } page ? page : $"https://github.com/{UpdateService.Repository}/releases";
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void Refresh()
    {
        var s = _updates.Status;
        IsWorking = s.Stage != UpdateStage.Idle;
        UpdateAvailable = s.UpdateAvailable && !IsWorking;
        LatestText = s.Latest is { } r
            ? r.Version.ToString(3) + (r.PublishedAt is { } at ? $" (phát hành {at.ToLocalTime():dd/MM/yyyy})" : "")
            : s.CheckedAt is null ? "Chưa kiểm tra" : "Chưa có";
        CheckedText = s.CheckedAt is { } c ? c.ToLocalTime().ToString("HH:mm dd/MM/yyyy") : "Chưa kiểm tra";
        Message = s.Message;
        Error = s.Error;
        Percent = s.DownloadPercent;
        Notes = s.Latest is { Notes.Length: > 0 } n ? n.Notes.Trim() : null;
        InstallText = s.Latest is { } l
            ? $"Tải và cài bản {l.Version.ToString(3)} ({l.InstallerSize / 1048576.0:0.#} MB)"
            : "Tải và cài bản mới";
        CheckCommand.NotifyCanExecuteChanged();
    }
}
