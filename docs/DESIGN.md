# LiveTool 2.0.4: quy tắc thiết kế

Giao diện phẳng, gọn, đồng nhất theo tinh thần **shadcn/ui**, vẽ bằng WinForms thuần (không thư viện ngoài), tối ưu bộ nhớ và tài nguyên hệ thống để treo 30 luồng liên tục hàng năm trên Windows 7 SP1+ / Server 2012 R2+.

## 1. Kiến trúc Hybrid & Bền bỉ dài hạn
- **Tầng phát:** Mỗi luồng chạy một `LiveEngine.exe` (x86) + một `ffmpeg.exe` (6.1.1-essentials dùng chung từ thư mục `app\`, thuần `msvcrt.dll`) + một `KillOnCloseJob`.
  - Đọc ống dẫn `stdout`/`stderr` qua thread riêng và đóng tường minh toàn bộ `StandardInput`/`StandardOutput`/`StandardError` để triệt tiêu rò rỉ handle/RAM sau mỗi lần restart FFmpeg.
  - Làm mới phiên FFmpeg định kỳ mỗi 14 ngày để phòng tràn timestamp FLV 32-bit ở ngày 24.85; ghi `status.json` dạng buffered giảm IOPS cho VPS; dự phòng tự chuyển YouTube Backup Ingest khi máy chủ chính lỗi 3 lần liên tiếp và báo cờ `UsingBackupServer` về UI.
- **Tầng UI & Tách bạch Taskbar:** Hợp nhất Màn chính (`MainForm`) và tối đa 30 cửa sổ pop-up nhỏ (`StreamPopupForm`, `248×134`) vào duy nhất tiến trình `YoutubeLiveTool.exe` thông qua `LiveToolAppContext`. `StreamPopupForm` đặt `AppUserModelID` riêng qua `TaskbarHelper` để tách nhóm Taskbar hoàn toàn khỏi `MainForm`. Hỗ trợ đổi tên hiển thị luồng trực tiếp khi đang phát (0 ms gián đoạn) ở Chi tiết, System Menu pop-up và chuột phải `StreamRow`.
- **Quét nền & đồng bộ:** Màn chính dùng 1 timer 2 giây đẩy việc quét JSON/Mutex sang luồng nền (`Task.Run`), tự động mở pop-up (khôi phục đúng trạng thái thu nhỏ/vị trí) cho mọi luồng đang hoạt động, bù FPS ngay qua `FpsResolver` kể cả khi engine bản cũ đang chạy dở, cảnh báo trùng Stream Key giữa các luồng và kiểm tra giải mã DPAPI thực tế cho Google Drive.
- **Service Session 0:** Khi Windows Service đang chạy, nút Bắt đầu / Thêm luồng đánh thức `WatchdogService` qua `Global\LiveTool.Watchdog.Wake.*` để mở `LiveEngine.exe` trực tiếp trong Session 0, không rớt khi RDP Log off; `AclUtil` xoá sạch Explicit ACE trên cả file con (`config.json`, `settings.json`).
- **Không rò bộ nhớ:** Tooltip gắn theo vòng đời từng `Form` (`UiKit.Hint`), giải phóng đầy đủ `ToolTip`, `Timer`, `ImageList`, `ContextMenuStrip`, `ToolStripDropDown`, `Icon`, `CancellationTokenSource`, `IPropertyStore` và `Process`.

## 2. Màu (zinc) & Trạng thái
- Nền: `#FFFFFF`, Viền: `#E4E4E7`, Muted: `#F4F4F5`, Chữ chính: `#09090B`, Chữ phụ: `#71717A`, Primary: `#18181B`, Danger: `#DC2626`.
- Trạng thái (chấm 10px): Đang phát `#16A34A`, Đang kết nối lại `#CA8A04`, Đang chuẩn bị `#2563EB`, Chờ lịch `#7C3AED`, Lỗi `#DC2626`, Đã dừng `#71717A`, Mất liên lạc `#D4D4D8`.

## 3. Chữ, Kiểm tra Video & Tương thích Windows 7
- Font: `Segoe UI`. Trên Windows 8+ dùng `Segoe UI Semibold`, trên Windows 7 SP1 tự chuyển về `Segoe UI` Bold để không bị rơi về `Microsoft Sans Serif`.
- Pop-up `248×134` bọc `SuspendLayout` / `PerformAutoScale` theo DPI để không cắt/chồng control ở DPI 125%–200%.
- Kiểm tra video mặc định bật đủ điều kiện YouTube Live (`MaxKeyframeSec = 4` gồm cả khoảng trống đầu/cuối, bắt buộc có tiếng, cảnh báo VFR, chặn 10-bit H.264 & video có cờ xoay, cảnh báo full-range `yuvj420p` / HDR `bt2020`, `FPS > 60`, kích thước lẻ / `> 4K`, bitrate vượt ngưỡng, lệch `tbn`/profile, gợi ý kênh Stereo 44.1 / 48 kHz); Chuẩn hoá hỗ trợ FPS phân số (`24000/1001`, `30000/1001`, `60000/1001`), AAC `192k`, `bt709`/`tv` và `-video_track_timescale 90000`.
- Lịch phát đi kèm khung gợi ý YouTube Studio động (Auto-start, Auto-stop, DVR, Normal latency) và chặn giờ bắt đầu quá khứ khi tạo/chỉnh sửa (`ValidateForEdit`).

## 4. Đồng hồ & Lịch phát (UTC+7)
- Mọi lịch phát (`Chạy ngay` / `Lên lịch` / `Dừng lúc`) và nhật ký đều cố định theo **Giờ Việt Nam (UTC+7)** qua `VnClock` (kể cả chuỗi ISO không ghi offset).
- Toàn bộ timeout và đếm nhịp nội bộ của `LiveEngine` dùng `VnClock.MonoMs` (`Stopwatch`).

## 5. Hành vi đóng / dừng & An toàn thao tác
- **X ở pop-up nhỏ khi luồng đang phát/chờ lịch:** Hỏi đúng 2 nút **Dừng luồng và đóng** / **Huỷ** (nút mặc định là **Huỷ**).
- **Thu nhỏ (–) ở pop-up nhỏ:** Thu nhỏ về thanh tác vụ (Taskbar) với tên luồng + chấm màu trạng thái, tuyệt đối không ẩn mất khỏi cả cửa sổ lẫn Taskbar; mọi luồng đang phát đều tự có pop-up.
- **X ở màn chính:** Khi có pop-up luồng đang mở, chỉ ẩn màn chính khỏi cửa sổ lẫn Taskbar để chạy ngầm, không ảnh hưởng pop-up và không dừng `LiveEngine` (mở lại qua shortcut hoặc System Menu của pop-up).
- **Xoá video / Huỷ thêm luồng:** Chế độ `Di chuyển` chỉ xoá file gốc sau khi bấm **Tạo luồng** thành công.
