using DisplayBoard.Core.Models;

namespace DisplayBoard.Core.Interfaces;

public interface IDisplayViewDefinition
{
    string Id { get; }
    string Name { get; }

    /// <summary>False khi view không có gì để hiển thị; vòng xoay sẽ bỏ qua view này.</summary>
    bool HasContent(DisplayDataSnapshot snapshot);

    /// <summary>Thời gian view cần để hiển thị hết (vd số trang của bảng chi tiết). Null = dùng thời gian cấu hình.</summary>
    TimeSpan? GetRequiredDuration(DisplayDataSnapshot snapshot) => null;

    /// <summary>
    /// Như trên, biết thêm đây là lượt thứ mấy view được chiếu (đếm từ 0) — cảnh Video mỗi lượt phát một video khác.
    /// </summary>
    TimeSpan? GetRequiredDuration(DisplayDataSnapshot snapshot, int round) => GetRequiredDuration(snapshot);

    /// <summary>
    /// True = thời gian lấy đúng <see cref="GetRequiredDuration(DisplayDataSnapshot, int)"/>, bỏ qua số giây cấu hình và giới hạn
    /// trang (cảnh Video phát theo độ dài video).
    /// </summary>
    bool ExactDuration => false;
}
