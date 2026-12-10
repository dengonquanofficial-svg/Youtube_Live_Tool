# Youtube Live Tool

Công cụ phát livestream YouTube 24/7 cho Windows: mỗi luồng một thư mục, một tiến trình riêng. Một luồng gặp sự cố không ảnh hưởng luồng khác. Chỉ **copy** video (không chuyển mã khi phát), nên CPU rất thấp, chạy tốt trên VPS yếu và treo được nhiều tháng.

**Phiên bản:** 1.0.0 · **Hệ điều hành:** Windows 7 SP1 trở lên (.NET Framework 4.8, Win10/11 có sẵn)

## Tải và chạy
1. Tải `YoutubeLiveTool.exe` ở mục [Releases](../../releases).
2. Đặt file vào một thư mục riêng có quyền ghi, ví dụ `D:\Live\`.
3. Nhấn đúp `YoutubeLiveTool.exe`. Lần đầu chạy, tool tự tạo đủ cấu trúc ngay trong thư mục đó:

```
D:\Live\
  YoutubeLiveTool.exe     màn chính (file bạn mở)
  settings.json           cài đặt chung
  HUONG-DAN-VPS.txt       hướng dẫn triển khai VPS
  _bin\                   LiveEngine.exe, LiveView.exe, ffmpeg.exe, ffprobe.exe
  streams\<tên luồng>\    mỗi luồng: video, cấu hình, lịch, log
  logs\
```

Không cần cài đặt, không cần quyền admin. Muốn chuyển máy thì chép cả thư mục; riêng stream key được mã hoá theo máy nên cần nhập lại.

**Bản dùng thử:** tải `YoutubeLiveTool-Preview.exe` (cùng một chương trình, tên có chữ "Preview"). Bản này tự tạo 5 luồng mẫu và phát tới máy chủ `demo`: ffmpeg chạy thật nhưng không gửi gì lên YouTube.

## Tính năng
- **Màn chính:** bảng các luồng (trạng thái, FPS, bitrate, tốc độ, thời gian đã phát `d:hh:mm:ss`), thêm luồng, xoá luồng đã dừng. Đóng màn chính không ảnh hưởng luồng nào.
- **Cửa sổ nhỏ của từng luồng:** Bắt đầu / Dừng / Chi tiết. Thu nhỏ thì xuống khay hệ thống, luồng vẫn phát. Bấm X khi đang phát sẽ hỏi trước khi dừng.
- **Video:** 1 video thì lặp liên tục; nhiều video thì phát hết lượt rồi lặp lại, có thể xáo ngẫu nhiên. Cả hai đều chạy trên một kết nối, không ngắt giữa các bài.
- **Lịch phát:** Chạy ngay, hoặc Lên lịch giờ bắt đầu; giờ dừng tuỳ chọn (bỏ trống là phát vĩnh viễn).
- **Kiểm tra video bằng ffprobe** (chỉ cảnh báo, không chặn phát). Nút Chuẩn hoá chuyển mã một lần các file chưa đạt.
- **Tự phục hồi:**
  - Phát hiện treo và tự kết nối lại, thời gian chờ tăng dần.
  - Task Scheduler bật lại luồng khi máy khởi động lại.
  - ffmpeg được gắn với engine (Job Object), nên không có tiến trình mồ côi đẩy trùng luồng.
- **Bảo mật:**
  - Stream key và token Google được mã hoá bằng DPAPI, luôn được che trong log.
  - Google Drive (tuỳ chọn) dùng OAuth client của chính bạn, chỉ xin quyền đọc.
- **Cập nhật:** thay exe mới rồi mở lại là mọi luồng nhận bản mới. Luồng đang phát không bị ngắt.

## Build từ mã nguồn
Cần .NET SDK (6 trở lên) và một bản `ffmpeg.exe` / `ffprobe.exe` cho Windows.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -FfmpegDir "C:\ffmpeg\bin" -Out "D:\Live\YoutubeLiveTool.exe"
```

Kết quả: một file exe duy nhất đã nhúng LiveEngine, LiveView, ffmpeg, ffprobe và hướng dẫn. Bản phát hành nằm trong `dist\`.

Cấu trúc mã nguồn:

| Thư mục | Nội dung |
|---|---|
| `src/Core` | Mã dùng chung |
| `src/LiveEngine` | Engine chạy ẩn, giám sát ffmpeg của một luồng |
| `src/LiveView` | Cửa sổ của một luồng |
| `src/LiveTool` | Màn chính và trình cài đặt |
| `src/Ui` | Control vẽ phẳng |

Quy tắc giao diện xem trong [docs/DESIGN.md](docs/DESIGN.md).

## FFmpeg
Bản phát hành có kèm `ffmpeg.exe` và `ffprobe.exe` của dự án [FFmpeg](https://ffmpeg.org). Đây là bản build tĩnh cho Windows, cấp phép GPL, giữ nguyên không sửa đổi. Mã nguồn FFmpeg có tại https://ffmpeg.org/download.html. Youtube Live Tool gọi ffmpeg như một chương trình riêng.
