# Display Board – Bảng sản lượng trên TV

App Windows chạy trên một máy chủ ở xưởng: lưu sản lượng của các chuyền, cho tổ trưởng nhập số trên điện thoại, và trình chiếu dashboard lên các TV trong mạng LAN (hoặc TV cắm thẳng vào máy chủ).

> **Bốn phiên bản, mỗi bản một nhánh:** `master` là bản 1.x (TV nối thẳng vào máy có Excel, app chỉ đọc Excel). `v2-lan` là bản 2.x: máy có Excel làm máy chủ, TV xem qua trình duyệt trong mạng LAN. `v3` là bản 3.x: như 2.x và thêm trang nhập liệu cho tổ trưởng, ghi vào Excel. `v4` (nhánh này) là bản 4.x: số liệu lưu trong SQLite, Excel chỉ để xuất và nhập dữ liệu cũ. Bộ cài bản sau cài đè lên bản trước.

## Bản 4.x: SQLite là nơi lưu chính

- Toàn bộ số liệu nằm trong `sanluong.db` (SQLite) ở **thư mục dữ liệu**, mặc định `C:\Users\Public\Documents\DisplayBoard` (đổi ở Trang chủ, mục DỮ LIỆU). Không cần cài Excel trên máy chủ.
- Chỉ app trên máy chủ mở file này. Mỗi lần ghi chạy trong một transaction và được ghi vào **nhật ký** (ai sửa, lúc nào, số cũ, số mới).
- Số trên TV do `DisplayCalculator` tính, đúng như các công thức của sheet `HIEN_THI` trong mẫu V20. Test `ExcelExportFormulaTests` xuất ra Excel, cho LibreOffice tính lại và so từng ô.
- **Nhập liệu** `http://<IP máy chủ>:5080/nhap`: tổ trưởng đăng nhập bằng PIN, nhập kế hoạch, sản lượng từng giờ và hàng lỗi (kèm ảnh) cho ngày hôm nay.
- **Trang quản lý** `http://<IP máy chủ>:5080/quan-ly`, chỉ người được tích **Quản lý** ở tab Nhập liệu:
  - sửa kế hoạch, sản lượng giờ và hàng lỗi của bất kỳ ngày nào, chép kế hoạch của ngày làm trước;
  - mục tiêu tháng, danh mục chuyền / sản phẩm / ca / lý do / loại lỗi, lịch nghỉ và làm bù;
  - chọn ngày TV hiển thị, xem nhật ký sửa, tải file Excel theo ngày hoặc tháng;
  - nhập dữ liệu từ file Excel V20 của bản 3.x (đọc và so số trước, xác nhận mới thay dữ liệu).
- **Mã PIN:** mọi người ít nhất 6 số (từ 4.0.3). PIN 4 số của bản cũ: app không cho lưu danh sách người nhập liệu cho đến khi đổi; tổ trưởng vẫn đăng nhập `/nhap` được trong lúc chờ đổi, còn quản lý bị từ chối ở trang quản lý. Sai PIN 5 lần thì địa chỉ máy đó bị khoá 15 phút.
- **Sao lưu:** mỗi ngày một bản `sanluong_năm-tháng-ngày.db`, giữ 30 bản gần nhất (đổi ở tab Cài đặt). Mặc định nằm trong `SaoLuu` của thư mục dữ liệu, tức cùng ổ đĩa; nên chọn **Thư mục sao lưu** ở ổ khác, USB hoặc thư mục OneDrive. Trước mỗi lần nhập file Excel, app sao lưu thêm một bản `sanluong_năm-tháng-ngày_giờphútgiây_truoc-nhap.db`; các bản này không bị xoá tự động.
  Khôi phục: thoát app, chép bản sao lưu vào thư mục dữ liệu và đổi tên thành `sanluong.db`.
- **PPH (năng suất theo người, từ 4.1.0):**
  - PPH thực tế = sản lượng ÷ (số công nhân × số giờ đã chạy). Số giờ đã chạy là tổng độ dài các khung giờ đã nhập sản lượng (giờ cuối của đợt có thể ngắn hơn 60 phút).
  - **PPH mục tiêu** do nhân viên bấm giờ đo trên chuyền, nhập theo **từng chuyền, từng ngày** (cùng mã hàng mà khác chuyền thì PPH khác nhau). Có PPH mục tiêu và số công nhân thì **MT/giờ = PPH × số công nhân** (tự tính, không sửa tay) và MT ngày = MT/giờ × giờ ca. Không nhập PPH thì nhập MT/giờ tay như cũ; khi đó PPH mục tiêu = MT/giờ ÷ số công nhân.
  - Nhập ở `/nhap` (Sửa kế hoạch) hoặc tab **Theo ngày** của `/quan-ly` (cột Số người, PPH MT). Số người và PPH của ngày làm trước được điền sẵn; nút **Chép kế hoạch ngày trước** chép cả hai.
  - TV: màn `detail` có cột **Số người** và **PPH thực tế / MT** (xanh ≥ 100%, vàng ≥ 90%, đỏ dưới 90% so với PPH mục tiêu); dòng TỔNG là PPH chung của các chuyền có số người.
  - File `sanluong.db` được nâng cấp tự động (thêm cột `pph_muc_tieu`); bản 4.0.x không mở được file đã nâng cấp. Mẫu Excel V20 chưa có cột PPH nên file Excel xuất ra không có PPH mục tiêu (MT/giờ vẫn đúng).
- **Cảnh Video (từ 4.2.0):** tab **Quản lý video** của `/quan-ly`, riêng với video hàng lỗi.
  - Tải video lên (MP4, WebM, MOV…, tối đa 300 MB/video; lưu ở `images\video_tv` trong thư mục dữ liệu), đặt tiêu đề, nội dung (mỗi dòng một ý), banner (chọn màu, có thể cho chữ chạy), ngày hiện từ–đến, bật/tắt, thứ tự phát và TV nào chiếu (từng TV mạng hoặc màn hình HDMI cắm vào máy chủ).
  - Mỗi video chọn một bố cục: **A** đầu trang như các cảnh khác, video bên trái, khung NỘI DUNG bên phải, banner dưới cùng; **B** video phủ cả màn, tiêu đề và nội dung đè lên video, banner sát đáy.
  - Thêm cảnh **Video** (`video`) vào danh sách xoay của TV trong app. Mỗi lượt xoay phát một video, lượt sau phát video kế tiếp; hết video thì chuyển cảnh ngay (hoặc cắt ở số giây tối đa đã đặt), không theo số giây của cảnh.
  - Mặc định tắt tiếng; tích **Bật tiếng** thì TV có loa phát tiếng (trình duyệt trên TV chặn tự phát có tiếng thì phát không tiếng). Bản WPF cần bộ giải mã Windows cho định dạng video đó.
  - File `sanluong.db` được nâng cấp tự động (thêm bảng `video_tv`); bản 4.1.x trở về trước không mở được file đã nâng cấp.
- **Cập nhật phần mềm (từ 4.3.0):** tab **Cập nhật** trong app trên máy chủ và tab **Cập nhật** của `/quan-ly`.
  - Hiện bản đang chạy, bản mới nhất trên GitHub Releases của repo này và ghi chú "Có gì mới". App tự kiểm tra 1 phút sau khi mở rồi mỗi 6 giờ, có bản mới thì báo ở khay hệ thống (không tự cài).
  - Bấm **Tải và cài**: tải `DisplayBoard-Setup-x.y.z.exe`, so mã SHA256 (của GitHub hoặc file `SHA256SUMS.txt`), sao lưu `sanluong_..._truoc-cap-nhat.db`, chạy bộ cài im lặng (`/SILENT /RESTARTAPP=1`, giữ chế độ cài cho mọi người hoặc một người), app tự tắt; bộ cài xong thì mở lại app. Cài trong Program Files thì Windows hỏi quyền (UAC) trên máy chủ.
  - Ghi chú "Có gì mới": nhập ô **notes** khi chạy Actions > Release (xuống dòng bằng `\n`), để trống thì lấy tên các PR.
  - Repo phải để public để máy chủ đọc được Releases mà không cần đăng nhập.
- **Tự xuất Excel:** mỗi ngày lúc 22:00 (đổi ở tab Cài đặt) ra `XuatExcel\SanLuong_năm-tháng-ngày.xlsx`, đúng mẫu V20, các cột tính vẫn là công thức.

## Bản 3.x: nhập liệu qua trình duyệt (ghi vào Excel)

- Tổ trưởng mở `http://<IP máy chủ>:5080/nhap` trên điện thoại, đăng nhập bằng mã PIN (đặt ở tab **Nhập liệu** của app, mỗi người một PIN, có thể giới hạn chuyền).
- Tab **Sản lượng**: chọn chuyền, app tự chọn giờ đang làm theo ca (CAU_HINH_CA), nhập số rồi **Ghi vào Excel**: số vào ô `GIỜ n` của dòng hôm nay ở `NHAP_LIEU`. Chuyền chưa có dòng hôm nay thì app tự tạo dòng mới, chép mã sản phẩm, ca, mục tiêu giờ từ ngày làm trước (sửa bằng **Sửa kế hoạch**). Số lớn hơn 3 lần mục tiêu giờ bị chặn.
- Tab **Hàng lỗi**: loại lỗi, số lượng, tối đa 4 ảnh/video: chụp ảnh, quay video bằng camera hoặc chọn ảnh/video có sẵn trong máy. Ảnh được thu nhỏ còn 1600px trên điện thoại; video gửi nguyên tệp, tối đa 100 MB (khoảng 1 phút 1080p), nhận MP4, MOV, M4V, WebM, MKV, AVI, 3GP (máy chủ kiểm tra nội dung tệp, không tin đuôi file). Tệp lưu vào `images\hang_loi`, thêm một dòng vào `HANG_LOI`; nhiều tệp ghi chung một ô `TÊN FILE ẢNH`, cách nhau bởi `; `.
- Tab **Đã gửi**: trạng thái từng phiếu (đang ghi, đang chờ Excel, đã ghi, lỗi).
- Máy chủ ghi qua **chính Microsoft Excel trên máy chủ** (COM), không sửa file trực tiếp: file đang mở thì ghi vào cửa sổ Excel đó rồi lưu, chưa mở thì mở ngầm, ghi, lưu, đóng. Nhờ vậy công thức tự tính lại và TV cập nhật ngay. Có người đang sửa ô trong Excel thì phiếu chờ và tự ghi khi họ bấm Enter/Esc (chờ tối đa 15 phút). Cần cài Excel bản desktop trên máy chủ.
- Chỉ ghi vào ô nhập tay (NGÀY, CHUYỀN, MÃ SẢN PHẨM, MÃ CA, MỤC TIÊU MỖI GIỜ, GIỜ 1–12; ở HANG_LOI: NGÀY, GIỜ, CHUYỀN, LOẠI LỖI, SỐ LƯỢNG, TÊN FILE ẢNH, GHI CHÚ). Cột tìm theo tiêu đề tiếng Việt nên dùng được file V20 trở lên.

## Bản 2.x: TV xem qua mạng LAN

- Máy chủ (máy có file Excel) chạy Display Board như bình thường. App mở máy chủ HTTP + WebSocket ở cổng 5080 (đổi ở tab **Máy chủ**).
- Tab **Trang chủ** là danh sách TV qua mạng: thêm/xoá TV, đặt tên, chọn nội dung riêng cho từng TV. Mỗi TV có địa chỉ riêng `http://<IP máy chủ>:5080/tv/<số>`; trang `http://<IP máy chủ>:5080/` liệt kê các TV.
- Bấm **Lưu & áp dụng** là TV đang mở nhận nội dung mới ngay. Cấu hình cũ từ 1.x tự chuyển thành TV1/TV2 qua mạng.
- TV cắm dây HDMI thẳng vào máy chủ vẫn dùng được ở tab **Chiếu trên máy này** (giống 1.x).
- Excel vừa lưu là máy chủ đẩy số mới sang TV ngay. Mất kết nối thì TV giữ số liệu gần nhất và tự kết nối lại.
- Có thể đặt **mã truy cập**: TV nhập một lần, hoặc mở địa chỉ có `?key=…`.
- Ảnh sản phẩm/thông báo được phát qua `/img/<mã>`; chỉ ảnh có trong dữ liệu mới được phát, không lộ đường dẫn trên máy.
- Giao diện web nằm trong `src/DisplayBoard.Server/wwwroot` (nhúng vào exe), vẽ lại đúng 10 màn hình của bản WPF ở khung 1920×1080 và co giãn theo TV.

## Yêu cầu

- Windows 10/11
- .NET 10 SDK (để build) hoặc .NET 10 Desktop Runtime (để chạy bản đã build)

## Chạy thử

```powershell
dotnet run --project src/DisplayBoard.App
```

1. Ở Trang chủ, mục **DỮ LIỆU**, bấm **Nhập từ file Excel cũ…** và chọn `samples/Theo_doi_san_luong_V20_mau.xlsx` để có số liệu thử trong `sanluong.db`.
2. Ở **TV XEM QUA MẠNG LAN**, chọn TV, tick các nội dung muốn chiếu, sắp thứ tự bằng ↑↓, bấm **Lưu & áp dụng**.
3. Bấm **Mở** để xem trang TV trong trình duyệt, hoặc xem ở tab **Xem trước**. TV nối dây: tab **Chiếu trên máy này** > **Bắt đầu trình chiếu**.
4. Khi đang trình chiếu, bấm X chỉ ẩn cửa sổ xuống khay hệ thống; thoát hẳn bằng menu **Thoát** ở khay.

Tạo lại file nội dung phụ mẫu `samples/display-content.xlsx`:

```powershell
dotnet run --project tools/DisplayBoard.SampleGenerator -- samples
```

## Đóng gói để cài cho khách

```powershell
powershell -ExecutionPolicy Bypass -File tools/publish.ps1
```

Tạo `dist/DisplayBoard-win-x64.zip`: một file `DisplayBoard.exe` chạy được trên Windows 10/11 64-bit mà không cần cài .NET, kèm thư mục `samples` và `HUONG_DAN.txt`.

Bộ cài (`DisplayBoard-Setup-<phiên bản>.exe`, dùng Inno Setup, script ở `tools/installer/DisplayBoard.iss`) được tạo tự động và đưa lên trang **Releases**: vào Actions > Release > Run workflow và nhập số phiên bản, hoặc đẩy tag dạng `v1.0.1`.

## File Excel sản lượng (bản 1.x–3.x)

**Mọi con số đều do công thức Excel tính**, để nhân viên dùng chính file đó kiểm tra. App chỉ đọc sheet `HIEN_THI` (bảng `tblHienThi`) và **không bao giờ ghi vào file**, không tự tính %, chênh lệch hay phần thiếu.

- 6 dòng dữ liệu, mỗi dòng một chuyền, và dòng **TỔNG CỘNG** ở cuối.
- Cột được nhận theo tiêu đề tiếng Việt (hàng 3): CHUYỀN, MÃ HÀNG, MỤC TIÊU TRONG NGÀY, THỰC TẾ TRONG NGÀY, % ĐẠT NGÀY, CÒN THIẾU, THIẾU NGÀY TRƯỚC, lũy kế và % tháng, GIỜ 1–12… Thiếu cột CHUYỀN, MỤC TIÊU TRONG NGÀY hoặc THỰC TẾ TRONG NGÀY thì app báo lỗi rõ tên cột.
- Ngày lấy từ cột NGÀY (hoặc ô ngày ở hàng tiêu đề).
- Trạng thái màu theo % Excel tính: Đạt ≥ 100%, Gần đạt 90–99%, Chậm < 90%.
- Dòng TỔNG CỘNG không cộng mục tiêu/lũy kế tháng theo mã hàng (mã có thể trùng giữa các chuyền), nên màn hình tháng hiện % theo từng chuyền và tổng lũy kế tháng của các chuyền.
- **File phải được Excel tính và lưu ít nhất một lần.** App đọc giá trị Excel đã tính sẵn trong file; file tạo bằng công cụ khác chưa mở bằng Excel sẽ bị báo "File chưa được Excel tính công thức".

### File nội dung phụ (không bắt buộc)

`display-content.xlsx` đặt cạnh file sản lượng (hoặc chọn file khác ở màn hình chính):

| Sheet | Cột |
|---|---|
| `SAN_PHAM` | Mã hàng, Tên hiển thị, Màu, Ảnh, Thứ tự |
| `THONG_BAO` | Tiêu đề, Nội dung, Ảnh nền, Từ ngày, Đến ngày, Thứ tự, Bật |
| `KHAU_HIEU` | Icon, Dòng 1, Dòng 2 |
| `CAU_HINH` | Khóa, Giá trị (`DonVi`, `TenCongTy`) |

Ảnh sản phẩm và ảnh nền thông báo đặt trong thư mục `images` cạnh file Excel. Ảnh sản phẩm đặt tên theo mã, ví dụ `883.jpg`.

## Các nội dung hiển thị

| Id | Nội dung |
|---|---|
| `overview` | Sản lượng hôm nay: tổng, mục tiêu, % hoàn thành, cột theo chuyền, phần thiếu hôm trước |
| `ranking` | Xếp hạng chuyền theo % hoàn thành |
| `product-progress` | Thẻ tiến độ từng chuyền (ngày và tháng) |
| `top-products` | Chuyền dẫn đầu / vượt mục tiêu |
| `not-met` | Chuyền chưa đạt |
| `notice` | Thông báo / thông điệp |
| `detail` | Bảng chi tiết từng chuyền (kèm số người và PPH), tự lật trang |
| `month-progress` | Lũy kế và % tháng từng chuyền |
| `lines` | Thẻ từng chuyền: mã hàng, thực tế/mục tiêu, %, tiến độ theo giờ, phần thiếu hôm trước |
| `hourly` | Sản lượng từng giờ (GIỜ 1–12) của mỗi chuyền, tô màu so với mục tiêu mỗi giờ, kèm % tiến độ theo giờ |
| `defects` | Hàng lỗi hôm nay. File V20: lưới ảnh QC chụp (sheet HANG_LOI, ảnh trong `images\hang_loi`), 6 ảnh/trang, kèm loại lỗi, số lượng và tổng số lỗi từng chuyền. Video hàng lỗi chiếu trong ô như ảnh, tự phát lặp lại, tắt tiếng (máy chạy app cần bộ giải mã Windows cho định dạng đó, vd. HEVC/WebM; thiếu thì ô báo không phát được). File V19: bảng số lỗi và tỷ lệ lỗi từng chuyền |
| `defects-4`, `defects-2` | Hàng lỗi như trên nhưng ảnh chiếm cả màn hình, tổng số lỗi ghi ở chân trang: `defects-4` là 4 ảnh xếp một hàng (ô dọc, hợp ảnh chụp dọc bằng điện thoại), `defects-2` là 2 ảnh rất lớn/trang |
| `video` | Video do quản lý tải lên ở tab Quản lý video, bố cục A hoặc B theo từng video, mỗi lượt một video |

**Phần thiếu hôm trước (cần bù)** chỉ tính trong cùng tháng: lấy ngày làm gần nhất trước đó của chuyền trong tháng. Ngày làm đầu tiên của tháng không mang phần thiếu của tháng trước sang (tháng trước coi như không đạt).

Mỗi TV có một danh sách nội dung tự xoay (mặc định 15 giây/trang). Nội dung không có dữ liệu được tự bỏ qua.

## Cấu hình và log

- Cấu hình: `%AppData%\DisplayBoard\display-config.json`
- Tên ứng dụng: khách tự đặt ở tab **Cài đặt → Tên ứng dụng** (để trống = Display Board)
- Log: `%LocalAppData%\DisplayBoard\logs\display-board-YYYYMMDD.log`

## Cấu trúc mã nguồn

```text
src/DisplayBoard.Core      SQLite (Data/ProductionStore), tính bảng hiển thị (Data/DisplayCalculator), sao lưu và xuất/nhập Excel
                           (Data/DataMaintenance), nhập liệu (Entry/EntryService), dựng snapshot, xoay trang (không phụ thuộc WPF)
src/DisplayBoard.App       WPF: cửa sổ chính, cửa sổ TV, 10 view, khay hệ thống
src/DisplayBoard.Server    Máy chủ LAN (Kestrel): /tv/{n}, /api/state, /ws, /img, /nhap, /quan-ly, và giao diện web trong wwwroot
tests/DisplayBoard.Tests   Unit test cho Core (chạy được trên mọi hệ điều hành)
tests/DisplayBoard.Server.Tests  Test máy chủ LAN: trang TV, playlist, mã truy cập, WebSocket, ảnh, đổi cổng, trang nhập liệu
tests/DisplayBoard.App.Tests  Render từng view ra PNG và bắt lỗi binding (chỉ Windows)
tools/DisplayBoard.SampleGenerator  Tạo file nội dung phụ mẫu
```

Đặc tả chi tiết: xem `display-board-app-spec.md` trong project.
