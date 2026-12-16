# Youtube Live Tool 2.0.4

Công cụ phát livestream YouTube 24/7 cho Windows (Windows 7 SP1 trở lên / Server 2012 R2+): kiến trúc **Hybrid** siêu nhẹ để treo ổn định **tới 30 luồng đồng thời** hàng tháng, hàng năm mà không rò rỉ tài nguyên.

**Phiên bản:** 2.0.4 · **Hệ điều hành:** Windows 7 SP1 trở lên (.NET Framework 4.8)

## Kiến trúc & Điểm mới v2.0.4
- **Tầng phát cô lập 100% & chạy dài hạn không rò rỉ (`Zero Leak`, `Zero SPOF`):**
  - Mỗi luồng chạy 1 tiến trình `LiveEngine.exe` (`x86` siêu nhẹ, ~11–12 MB Private RAM) + 1 `ffmpeg.exe` + 1 `KillOnCloseJob`.
  - Đóng/thu hồi tường minh `StandardInput`/`StandardOutput`/`StandardError` và luồng đọc ống dẫn sau mỗi lần restart FFmpeg (0 rò rỉ handle/RAM qua hàng nghìn lần kết nối lại).
  - Chủ động làm mới phiên FFmpeg định kỳ mỗi **14 ngày** để phòng ngừa tràn mốc thời gian FLV 32-bit ở ngày thứ 24.85, và ghi `status.json` dạng buffered (không tạo bão `FlushFileBuffers` lên đĩa VPS).
  - Tự động luân phiên sang YouTube Backup Ingest (`b.rtmp.youtube.com/live2?backup=1` / `b.rtmps.youtube.com/live2?backup=1`) sau 3 lần lỗi liên tiếp khi dùng máy chủ mặc định YouTube và hiển thị trạng thái `?backup=1` rõ ràng trên giao diện.
- **Chất lượng & tương thích YouTube Live tối ưu:**
  - Bộ lệnh FFmpeg 24/7 dùng `-fflags +genpts`, `-avoid_negative_ts make_zero`, `-map 0:V:0 -map 0:a:0?`, `-rtmp_live live`, `-rw_timeout 15000000`, giám sát ngưỡng RAM > 500 MB.
  - Mặc định kiểm tra chuẩn YouTube Live (`MaxKeyframeSec = 4`, thiếu audio, VFR, 10-bit, dải màu full-range `yuvj420p` / HDR `bt2020`, `FPS > 60`, kích thước lẻ / `> 4K`, bitrate vượt ngưỡng upload VPS, lệch `tbn`/profile, âm thanh > 2 kênh / sai sample rate, cờ xoay `rotate=90/270`).
  - Công cụ **Chuẩn hoá** hỗ trợ FPS phân số chuẩn (`24000/1001`, `30000/1001`, `60000/1001`), giữ đồng bộ `48 kHz` / `44.1 kHz` AAC **192k** Stereo với `aresample=...:async=1:first_pts=0,apad -shortest`, chuyển ma trận màu `lanczos:out_color_matrix=bt709:out_range=tv`, ép `-video_track_timescale 90000`, `open-gop=0` + `-force_key_frames "expr:gte(t,n_forced*2)"`, tự chuẩn hoá cả video đầu khi cần để toàn playlist khớp 100% chữ ký.
  - Bảo vệ độ dài đường dẫn an toàn `<= 235` ký tự ngay khi nhập video (`VideoImporter`) để tương thích `MAX_PATH` trên Windows 7 SP1.
- **Tầng giao diện hợp nhất, Đổi tên khi đang phát & Gợi ý YouTube Studio động:** `YoutubeLiveTool.exe` quản lý Màn chính và tối đa 30 cửa sổ pop-up siêu gọn (`248×134`, lưới thông số 2×2 tự đổi đơn vị `Mbps` khi `>= 10000 kbps`) trong cùng 1 tiến trình (~47 MB tổng khi mở đủ 30 pop-up), có **Mở tất cả pop-up**, **Xếp lưới pop-up**, gợi ý **Cài đặt YouTube Studio** cập nhật trực tiếp theo 4 chế độ lịch, cảnh báo trùng Stream Key giữa các luồng và kiểm tra giải mã DPAPI thực tế cho Google Drive.
  - Hỗ trợ **đổi tên hiển thị của luồng ngay khi đang phát (0 ms gián đoạn)** (từ cửa sổ Chi tiết, System Menu pop-up, hoặc chuột phải dòng ở Màn chính) mà giữ nguyên thư mục luồng và tiến trình đang live.
  - Tự khóa chỉnh sửa Video / Lịch phát / Stream key khi luồng đang chạy và chặn tạo/lưu lịch có giờ bắt đầu nằm trong quá khứ (`ValidateForEdit`).
  - Pop-up các luồng dùng nhóm Taskbar (`AppUserModelID`) tách biệt hoàn toàn khỏi Màn chính: mọi luồng đang hoạt động đều luôn tự mở pop-up hiện rõ trên Taskbar (có thể thu nhỏ xuống Taskbar vẫn hiện tên + chấm màu trạng thái, tuyệt đối không ẩn mất), chỉ đóng hẳn khi dừng luồng; menu hệ thống pop-up có mục **Mở màn chính**.
  - Bấm **X** ở Màn chính khi có pop-up luồng đang mở chỉ ẩn Màn chính khỏi màn hình lẫn Taskbar để chạy ngầm, giữ nguyên toàn bộ pop-up luồng trên Taskbar; mở lại Màn chính bằng shortcut ứng dụng hoặc menu **Mở màn chính** của pop-up.
  - Tính & bù **FPS** chuẩn xác dùng chung (`FpsResolver` + đo nhịp khung hình thực tế trong `FfmpegRunner`) cho cả các luồng đang chạy dở từ engine phiên bản cũ ngay sau khi cập nhật mà không cần khởi động lại luồng.
- **Nhỏ gọn tối đa (bỏ hoàn toàn `ffprobe.exe`):** Dùng 1 bản `ffmpeg.exe` 6.1.1-essentials thuần `msvcrt.dll` trong `%LocalAppData%\YoutubeLiveTool\app\`.
- **Đồng hồ chuẩn Việt Nam (UTC+7):** Lịch phát hỗ trợ chọn đầy đủ Ngày + Giờ (`00–23`) + Phút (`00–59`) theo giờ Việt Nam (`+07:00`, miễn nhiễm với ISO không offset trên VPS khác múi giờ); toàn bộ bộ đếm nội bộ dùng `Stopwatch` (`VnClock.MonoMs`).
- **Cài đặt 1-click, Gỡ sạch & Windows Service Session 0:**
  - `YoutubeLiveTool-Setup.exe` cài vào `%LocalAppData%\YoutubeLiveTool\app\`, ưu tiên chọn ổ ngoài NTFS cho dữ liệu, nâng cấp không ngắt luồng (`ReplaceZeroDowntime`), xóa Setup sau khi cài không ảnh hưởng.
  - Chế độ **Windows Service** (`LiveWatchdog.exe --service`) mở thẳng luồng mới vào **Session 0** qua `WakeEvent` (không rớt khi RDP Log off), tự chuyển DPAPI sang `v3m:` và khóa đệ quy ACL NTFS trên cả thư mục lẫn các file nhạy cảm con (`config.json`, `settings.json`).

## Cài đặt & Nâng cấp (1 file `.exe` duy nhất)
1. Tải **duy nhất 1 file** `YoutubeLiveTool-Setup.exe` (~29 MB) — vừa là trình cài đặt mới, vừa là trình nâng cấp tự động:
   - **Nếu máy chưa có phần mềm:** nhấp đúp để cài gọn vào `%LocalAppData%\YoutubeLiveTool\app\`, gợi ý lưu dữ liệu sang ổ ngoài NTFS trống nhiều nhất (ví dụ `D:\YoutubeLiveTool`), bấm **Cài đặt và mở ngay**.
   - **Nếu máy đã cài sẵn bản cũ (`v1.0.x` hoặc `v2.0.x`):** nhấp đúp sẽ **tự nhận diện bản cũ**, giữ nguyên **100% dữ liệu & cấu hình luồng**, tự dọn tệp cũ dư thừa (`LiveView.exe`, `ffprobe.exe`, `_bin\`, exe v1.x) lẫn tác vụ tự phục hồi `v1` cũ và **không ngắt các luồng đang phát**.
2. Sau khi cài hoặc nâng cấp xong, bạn có thể xoá file `YoutubeLiveTool-Setup.exe` mà không ảnh hưởng phần mềm.
3. Muốn gỡ bỏ: mở **Settings → Apps** (hoặc Control Panel → Programs and Features) → chọn **Youtube Live Tool** (hoặc bấm shortcut **Gỡ cài đặt Youtube Live Tool** trong Start Menu). Mặc định giữ lại thư mục dữ liệu trừ khi bạn tick chọn xoá.

## Build từ mã nguồn
Cần .NET SDK (6 trở lên) và file `ffmpeg.exe` tĩnh tương thích Win 7 SP1+:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 [-FfmpegExe "C:\path\ffmpeg.exe"]
```

Kết quả nằm trong `dist\YoutubeLiveTool-Setup.exe`.

| Thư mục | Nội dung |
|---|---|
| `src/Core` | Mã dùng chung (`VnClock`, `MiniJson`, `JsonFile`, `Media`, `FpsResolver`, `Secret`, `AclUtil`, `Schedule`, `Models`, `RotatingLog`, `ProcessUtil`, `InstallConfig`, `GoogleDrive`) |
| `src/LiveEngine` | Engine x86 chạy ẩn, giám sát `ffmpeg.exe` của một luồng |
| `src/LiveWatchdog` | Watchdog & Windows Service x86 (~70 KB) |
| `src/LiveTool` | Giao diện hợp nhất (Màn chính + 30 pop-up nhỏ + Chi tiết + Cài đặt chung) |
| `src/Setup` | Bộ cài 1-click và nâng cấp không gián đoạn |
| `src/Uninstall` | Trình gỡ cài đặt chuẩn Windows |
| `src/Ui` | Control vẽ phẳng không rò bộ nhớ |
| `tests/CoreTests` | Bộ kiểm thử tự động |
