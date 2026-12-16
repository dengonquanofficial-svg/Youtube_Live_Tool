# Đặc tả nâng cấp Youtube Live Tool v2.0.4 & Điều kiện PASS (Release Gate)

**Cơ sở tham chiếu:** Xây dựng nối tiếp bản **v2.0.3** (`09de59c`, `CoreTests: 56/56 passed`, Win 7 SP1+ / Server 2012 R2+, `.NET Framework 4.8`).  
**Kết quả kiểm toán độc lập đối chiếu trực tiếp:** UI cài đặt **YouTube Studio**, [Media.cs](../src/Core/Media.cs), [VideoListEditor.cs](../src/Ui/VideoListEditor.cs), [Schedule.cs](../src/Core/Schedule.cs), [ScheduleEditor.cs](../src/Ui/ScheduleEditor.cs), [Models.cs](../src/Core/Models.cs), [Engine.cs](../src/LiveEngine/Engine.cs), [DetailsForm.cs](../src/LiveTool/DetailsForm.cs), [StreamPopupForm.cs](../src/LiveTool/StreamPopupForm.cs), [StreamTable.cs](../src/LiveTool/StreamTable.cs), [KeyPage.cs](../src/LiveTool/KeyPage.cs), [AddStreamDialog.cs](../src/LiveTool/AddStreamDialog.cs), [GlobalSettingsForm.cs](../src/LiveTool/GlobalSettingsForm.cs).

---

## 1. Bất biến bắt buộc (Không được phá vỡ từ v2.0.3)

1. **Cô lập tầng phát 100% (`Zero SPOF`):** Mỗi luồng vẫn dùng `1 LiveEngine.exe` (x86, `< 16 MB` Private RAM, **không phụ thuộc `System.Xml`**) + `1 ffmpeg.exe` dùng chung + `1 KillOnCloseJob`.
2. **Tách bạch Taskbar & Không ẩn khay:** `MainForm` và `StreamPopupForm` giữ tách nhóm `AppUserModelID` (`TaskbarHelper`), chạy dưới `LiveToolAppContext`; luồng đang hoạt động luôn có pop-up trên Taskbar (thu nhỏ vẫn hiện tên + chấm màu).
3. **Nâng cấp không gián đoạn (`Zero-Downtime`):** Cập nhật bằng `YoutubeLiveTool-Setup.exe` giữ nguyên `100%` dữ liệu và **không làm thay đổi PID hay ngắt kết nối `LiveEngine.exe` / `ffmpeg.exe` đang live**.
4. **An toàn môi trường host khi phát triển/test:** Tuyệt đối **không** chạy Setup/Uninstall hoặc ghi/xoá lên `%LocalAppData%\YoutubeLiveTool\app` hoặc `DataDir` thật đang chạy trên máy dev; toàn bộ kiểm thử chạy trong thư mục tạm cô lập (`ctx.Root`).

---

## 2. Hướng dẫn & Gợi ý cài đặt YouTube Studio động theo ngữ cảnh

### 2.1. Ma trận chuẩn YouTube Studio theo 4 chế độ của app

| Tùy chọn YouTube Studio | 1. Live xuyên 24/7 (`Chạy ngay`, bỏ trống `Dừng lúc`) | 2. Live có thời hạn (`Chạy ngay` + có `Dừng lúc`) | 3. Đặt lịch chạy xuyên (có `Bắt đầu lúc`, bỏ trống `Dừng lúc`) | 4. Đặt lịch có thời hạn (có cả `Bắt đầu` & `Dừng lúc`) |
|---|---|---|---|---|
| **Stream latency** | **Normal latency** | **Normal latency** *(hoặc Low-latency nếu cần tương tác chat)* | **Normal latency** | **Normal latency** |
| **Enable Auto-start** | **BẬT** | **BẬT** | **BẮT BUỘC BẬT** *(nếu tắt: tới giờ chỉ vào Preview, không tự lên sóng)* | **BẮT BUỘC BẬT** *(nếu tắt: tới giờ chỉ vào Preview, không tự lên sóng)* |
| **Enable Auto-stop** | **BẮT BUỘC TẮT** *(nếu bật: rớt mạng vài phút, reboot VPS, hoặc làm mới phiên FLV định kỳ 14 ngày sẽ làm YouTube kết thúc luôn sự kiện)* | **BẬT** *(khi app dừng đúng giờ hẹn, YouTube tự kết thúc sự kiện gọn)* | **BẮT BUỘC TẮT** *(giữ sự kiện sống liên tục 24/7 sau khi đã lên sóng)* | **BẬT** *(YouTube tự kết thúc sự kiện khi qua giờ dừng)* |
| **Enable DVR** | **TẮT** nếu không cần tua lại *(DVR/bản ghi YouTube giới hạn tối đa 12 giờ)* | **BẬT** nếu phát ≤ 12 giờ | **TẮT** nếu phát > 12 giờ | **BẬT** nếu phát ≤ 12 giờ |
| **Unlist live replay once stream ends** | **BẬT** *(tránh bản ghi cắt dở 12h hiện công khai)* | Tuỳ chọn (**TẮT** nếu muốn giữ VOD công khai) | **BẬT** nếu chạy > 12 giờ | Tuỳ chọn |
| **360° video / Added delay / Closed captions** | **TẮT / None / TẮT** | **TẮT / None / TẮT** | **TẮT / None / TẮT** | **TẮT / None / TẮT** |
| **Privacy & Stream Key** | `Public` (khi phát thật); **1 luồng = 1 Stream Key riêng** | `Public`; 1 luồng = 1 Key riêng | `Public`; đặt giờ app sớm hơn ~1 phút so với giờ hẹn YouTube | `Public`; 1 Event + 1 Key riêng |

### 2.2. Triển khai UI chú thích động & Tooltip trong app
1. **Trong [ScheduleEditor.cs](../src/Ui/ScheduleEditor.cs)** (tự áp dụng đồng bộ cho cả `AddStreamDialog` và `DetailsForm → Lịch phát`):
   - Bổ sung khối **`Gợi ý cài đặt trên YouTube Studio`** (`WrapLabel` + `InfoTip`) cập nhật tức thì trong `OnChanged()` theo 4 tổ hợp ở Bảng 2.1:
     - **Tổ hợp 1 (`Chạy ngay` + không dừng):** *"YouTube Studio: BẬT Auto-start · TẮT Auto-stop (tránh mất phiên khi rớt mạng hoặc làm mới 14 ngày) · Normal latency · Nên TẮT DVR nếu chạy > 12h."*
     - **Tổ hợp 2 (`Chạy ngay` + có dừng):** *"YouTube Studio: BẬT Auto-start · BẬT Auto-stop · Normal latency (hoặc Low-latency) · BẬT DVR nếu phát ≤ 12h."*
     - **Tổ hợp 3 (`Lên lịch` + không dừng):** *"YouTube Studio: BẮT BUỘC BẬT Auto-start (tắt sẽ chỉ Preview) · BẮT BUỘC TẮT Auto-stop · Normal latency · TẮT DVR nếu phát > 12h."*
     - **Tổ hợp 4 (`Lên lịch` + có dừng):** *"YouTube Studio: BẮT BUỘC BẬT Auto-start · BẬT Auto-stop · Normal latency · BẬT DVR nếu phát ≤ 12h."*
   - Bổ sung `UiKit.Hint` cho khối gợi ý giải thích rõ **Normal latency** tương thích B-frames (`-bf 2`) tốt hơn **Ultra low-latency**, nhắc kiểm tra quyền riêng tư (**Public**) nếu đang để `Private`.
   - Bổ sung hàm công khai đọc chuỗi gợi ý (`YoutubeGuidanceText`) để test tự động kiểm chứng đủ 4 trường hợp.
2. **Trong [AddStreamDialog.cs](../src/LiveTool/AddStreamDialog.cs), [KeyPage.cs](../src/LiveTool/KeyPage.cs), [GlobalSettingsForm.cs](../src/LiveTool/GlobalSettingsForm.cs):**
   - Tooltip ở ô **Stream key** nhấn mạnh: *"Mỗi luồng chạy song song PHẢI dùng một Stream Key riêng trong YouTube Studio; dùng trùng key sẽ khiến 2 luồng đá nhau."*
   - Tooltip ở **Máy chủ RTMP** ghi rõ: *"Giữ mặc định `rtmp://a.rtmp.youtube.com/live2` (hoặc `rtmps://a.rtmps.youtube.com/live2`) để LiveEngine tự chuyển sang máy chủ dự phòng `?backup=1` khi lỗi 3 lần liên tiếp."*

---

## 3. Cho phép đổi tên luồng ngay khi đang chạy (0 ms gián đoạn)

### 3.1. Nguyên tắc an toàn dữ liệu
- **CHỈ cập nhật trường `StreamConfig.Name` trong `config.json`** thông qua mẫu đọc tươi ngay trước khi ghi:
  - Đọc `var fresh = StreamConfig.Load(p);` → gán `fresh.Name = newName;` → `fresh.Save(p);` (atomic via `JsonFile`).
  - **TUYỆT ĐỐI KHÔNG** đổi tên thư mục `P.Dir` trên đĩa vì `LiveEngine.exe`, `ffmpeg.exe`, `Mutex` (`InstanceLock.EngineName(p)`), `logs\`, `state\` đang gắn với đường dẫn thư mục gốc.
- Khi `config.json` chỉ đổi `Name`, `Engine.ReloadConfig` ([Engine.cs](../src/LiveEngine/Engine.cs)) tự cập nhật cấu hình trong RAM và **không dừng hay restart `ffmpeg.exe`**.

### 3.2. Quy tắc kiểm tra tên hiển thị
Viết helper dùng chung (ví dụ `StreamProvisioner.ValidateDisplayName(string appDir, string dataDir, string currentStreamDir, string newName)`):
1. Sau `Trim()` không được rỗng; độ dài `1..60` ký tự.
2. Không chứa ký tự điều khiển (`char.IsControl(ch)`).
3. Không trùng tên hiển thị hiệu dụng (`string.IsNullOrEmpty(cfg.Name) ? p.Name : cfg.Name`, so sánh `StringComparison.OrdinalIgnoreCase`) với **bất kỳ luồng nào khác** trong `DataDir` (bỏ qua chính thư mục `currentStreamDir`).

### 3.3. Điểm thao tác UI & Đồng bộ hiển thị
1. **[DetailsForm.cs](../src/LiveTool/DetailsForm.cs):**
   - Thêm thanh/hàng đổi tên hiển thị ở đầu cửa sổ (hoặc nút **`Đổi tên...`** mở `FluentDialog` gọn), **LUÔN MỞ KHOÁ kể cả khi `IsLocked == true`** (luồng đang phát hoặc chờ lịch).
   - Cập nhật nội dung `_lockBanner`: *"Luồng đang hoạt động — đã khoá chỉnh sửa Video, Lịch phát và Stream key (vẫn đổi tên luồng được). Bấm Dừng ở pop-up để sửa cấu hình phát."*
   - Trong `RefreshStatus(bool alive)`: đồng bộ lại `Text = displayName + " · Chi tiết"`.
2. **[StreamPopupForm.cs](../src/LiveTool/StreamPopupForm.cs):**
   - Thêm mục **`Đổi tên luồng...`** (`SC_RENAME_STREAM`) vào Win32 System Menu của pop-up (ngay trên hoặc cạnh `Mở màn chính`), xử lý trong `WndProc`.
   - Tạo phương thức công khai/internal `RenameStream(string newName)` (hoặc `PromptRename(IWin32Window owner)`), khi lưu thành công gọi `ApplySnapshot` / `RefreshImmediate()` để cập nhật tức thì `_name.Text`, tiêu đề Taskbar `Text` và `MainForm` `StreamTable`.
3. **[MainForm.cs](../src/LiveTool/MainForm.cs) / [StreamTable.cs](../src/LiveTool/StreamTable.cs):**
   - Bổ sung menu ngữ cảnh chuột phải trên dòng `StreamRow` (ví dụ: *Mở pop-up*, *Chi tiết*, *Đổi tên luồng...*) giúp đổi tên trực tiếp từ bảng chính bất kể luồng đang chạy hay dừng.
   - Bảo đảm `Audit_All_Forms_No_Button_Clipping` phủ đầy đủ bố cục mới trên `DetailsForm` và mọi Form ở cả kích thước mặc định lẫn `MinimumSize`.

---

## 4. Khắc phục chất lượng video/âm thanh & toàn bộ lỗi kiểm toán v2.0.3

| Mã | Mức độ | Tệp đích | Lỗi / Điểm yếu hiện tại (v2.0.3) | Cách khắc phục bắt buộc (v2.0.4) |
|---|---|---|---|---|
| **Q-01** | **Cao** | [Media.cs](../src/Core/Media.cs), [VideoListEditor.cs](../src/Ui/VideoListEditor.cs) | `NormalizeBad()` chỉ lấy `w, h, fps` từ `Videos[0]` và ép `int ifps` + `44.1 kHz` cố định; nếu `Videos[0]` là `48 kHz` hoặc `29.97 fps` (`23.976 fps`) hoặc `MP3`, chuẩn hoá các file sau xong vẫn lệch `Signature` mãi mãi → ghép concat `-c copy` dễ mất tiếng/lệch nhịp. | 1) `Normalizer.Run` nhận thêm `int targetSampleRate` (`48000` mặc định, hoặc khớp `Videos[0]` là `44100`/`48000`) và nâng audio mặc định lên **AAC `192k` Stereo**.<br>2) Hỗ trợ FPS phân số chuẩn (`23.976` → `24000/1001`, `29.97` → `30000/1001`, `59.94` → `60000/1001`) trong filter `fps=` kèm `-g` đồng nhất và `-force_key_frames "expr:gte(t,n_forced*2)"` (giữ chính xác mỗi 2 giây).<br>3) Khi `Videos[0]` có thông số không chuẩn (VFR, không tiếng, rotated, không phải H.264/AAC-MP3, MP3 khác 44.1kHz, hoặc playlist dùng sample rate / fps lệch nhau mà các bài còn lại cần chuẩn hoá), `NormalizeBad()` đưa cả `Videos[0]` vào danh sách chuẩn hoá để sau 1 lần bấm **Chuẩn hoá**, toàn bộ playlist đồng nhất 100% (`Ok = true`, 0 vòng lặp lỗi). |
| **Q-02** | **Cao** | [Media.cs](../src/Core/Media.cs) | `Normalizer.Run` gắn `-colorspace bt709 -color_primaries bt709 -color_trc bt709` ở ≥720p nhưng `scale` không chuyển ma trận màu (`out_color_matrix=bt709:out_range=tv`) và không có `-color_range tv`, dễ lệch màu/bết đen khi nguồn là `bt601`, `bt2020`/HDR hoặc `yuvj420p`. | Ở ≥720p dùng `scale=...:flags=lanczos:out_color_matrix=bt709:out_range=tv` + `-color_range tv -colorspace bt709 -color_primaries bt709 -color_trc bt709`; ở &lt;720p dùng `scale=...:flags=lanczos:out_range=tv` + `-color_range tv`. Thêm phát hiện `yuvj420p` (full-range) hoặc `bt2020`/`smpte2084`/`arib-std-b67` trong `MediaProbe` để cảnh báo nên chuẩn hoá. |
| **Q-03** | **Cao** | [Media.cs](../src/Core/Media.cs) | `Normalizer` chưa cố định `-video_track_timescale 90000`; `MediaProbe` chưa tách `tbn` (`TimeBase`) và H.264 `Profile` (`High/Main/Baseline`), nên 2 file cùng độ phân giải/FPS nhưng khác `tbn`/profile vẫn báo `✓ Tốt` dù nối `-f concat -c copy` có nguy cơ khựng/tua nhanh hoặc `Non-monotonic DTS`. | Thêm `-video_track_timescale 90000` vào `Normalizer.Run`. Bổ sung tách `Timescale` (`tbn`) và `VideoProfile` trong `MediaProbe.ParseVideoBody`; đưa vào `ProbeResult.Signature` để phát hiện mismatch khi kiểm tra playlist. |
| **Q-04** | **Trung bình** | [Media.cs](../src/Core/Media.cs) | `MediaProbe` chưa kiểm tra `FPS > 60`, kích thước lẻ (`Width % 2 != 0`), > 4K (`3840x2160`), hoặc bitrate tổng quá cao từ nguồn Premiere/CapCut (30–50 Mbps) dễ gây nghẽn mạng VPS / `speed < 0.95x`. | Parse thêm bitrate (`bitrate: ... kb/s`) trong `ParseProbeOutput`; bổ sung cảnh báo rõ ràng trong `MediaProbe.Probe` khi: FPS &gt; 60, kích thước lẻ hoặc &gt; 3840×2160, bitrate video cao vượt ngưỡng YouTube Live khuyến nghị (ví dụ &gt; 15,000 kbps ở ≤1080p hoặc &gt; 40,000 kbps ở &gt;1080p). |
| **B-01** | **Trung bình** | [Schedule.cs](../src/Core/Schedule.cs), [ScheduleEditor.cs](../src/Ui/ScheduleEditor.cs), [AddStreamDialog.cs](../src/LiveTool/AddStreamDialog.cs), [SchedulePage.cs](../src/LiveTool/SchedulePage.cs) | `ScheduleConfig.Validate(now)` không kiểm tra `OnceStart <= now` → user chọn nhầm giờ quá khứ không được báo lỗi và luồng chạy ngay ngoài ý muốn. | Thêm overload/phương thức `ValidateForEdit(DateTimeOffset now)` (hoặc `bool requireFutureStart = true`) chặn `KindOnce` có `OnceStart <= now` khi tạo luồng / lưu lịch / chỉnh trong `ScheduleEditor`; **giữ nguyên `ScheduleConfig.Validate(now)` / `IsActive(now)` không chặn khi luồng đã bấm Bắt đầu trước đó** để không làm lỗi luồng đang chạy đã vượt qua mốc `OnceStart`. |
| **B-02** | **Trung bình** | [Services.cs](../src/LiveTool/Services.cs), [AddStreamDialog.cs](../src/LiveTool/AddStreamDialog.cs), [KeyPage.cs](../src/LiveTool/KeyPage.cs), [StreamPopupForm.cs](../src/LiveTool/StreamPopupForm.cs) | Cho phép trùng Stream Key giữa các luồng trong `DataDir` → 2 luồng chạy song song cùng 1 key sẽ tự đá nhau mất sóng liên tục. | Thêm `StreamRepository.FindDuplicateKeyStream(appDir, dataDir, plainKey, excludeStreamDir)`: cảnh báo xác nhận (chỉ rõ tên luồng bị trùng key, **không lộ raw key**) khi Tạo luồng, Lưu key, và Bắt đầu luồng nếu có luồng khác dùng chung key. |
| **U-01** | **Nhỏ** | [StreamTable.cs](../src/LiveTool/StreamTable.cs) | Cột `Bitrate` rộng `84px` bị cắt `...` với luồng 1440p/4K (ví dụ `18000 kbps`). | Định dạng `>= 10000` thành `(kbps / 1000.0).ToString("0.0", InvariantCulture) + " Mbps"` (dưới `10000` giữ `kbps`). |
| **U-02** | **Nhỏ** | [Models.cs](../src/Core/Models.cs), [Engine.cs](../src/LiveEngine/Engine.cs), [StreamPopupForm.cs](../src/LiveTool/StreamPopupForm.cs), [StreamTable.cs](../src/LiveTool/StreamTable.cs) | Trạng thái failover sang máy chủ dự phòng `?backup=1` chưa hiển thị trên UI. | Thêm `bool UsingBackupServer` vào `StreamStatus` (`ToDict`/`FromDict` giữ tương thích ngược), ghi từ `Engine._useBackupServer`, và hiển thị trong tooltip của `StreamPopupForm` + `StreamRow` (cột tooltip / chi tiết). |
| **U-03** | **Nhỏ** | [Models.cs](../src/Core/Models.cs), [GlobalSettingsForm.cs](../src/LiveTool/GlobalSettingsForm.cs) | `RootSettings.GoogleConnected` chỉ kiểm tra chuỗi mã hoá khác rỗng → copy sang máy khác / tài khoản khác vẫn hiện `✓ Đã kết nối`. | Kiểm tra giải mã thực tế `Secret.Unprotect(...)` không null/rỗng; phân biệt rõ 3 trạng thái trên `GlobalSettingsForm`: *Chưa kết nối*, *✓ Đã kết nối*, hoặc *Không giải mã được (hãy kết nối lại)* (màu đỏ/vàng). |
| **C-01** | **Nhỏ** | [KeyPage.cs](../src/LiveTool/KeyPage.cs), [StreamPopupForm.cs](../src/LiveTool/StreamPopupForm.cs) | Gọi `_f.AskApplyNow()` trong `KeyPage.Save()` là code chết vì `KeyPage` bị khoá khi luồng đang chạy. | Dọn bỏ `AskApplyNow()` và `RequestRestart()` nếu không còn điểm gọi hợp lệ nào khác trong solution. |

---

## 5. Nâng phiên bản & Đồng bộ tài liệu (2.0.4)

1. Cập nhật phiên bản `2.0.4` / `2.0.4.0` tại:
   - [Directory.Build.props](../Directory.Build.props)
   - [Setup.csproj](../src/Setup/Setup.csproj)
   - [InstallerEngine.cs](../src/Setup/InstallerEngine.cs) (`CurrentVersion = "2.0.4"`)
2. Cập nhật tài liệu lên **2.0.4**:
   - [README.md](../README.md)
   - [HUONG-DAN-VPS.txt](HUONG-DAN-VPS.txt) *(kèm mục hướng dẫn ngắn gọn cấu hình YouTube Studio 24/7 vs có hẹn giờ)*
   - [DESIGN.md](DESIGN.md)

---

## 6. Điều kiện PASS bắt buộc (Release Gate v2.0.4)

Mọi mục dưới đây **PHẢI đạt 100%** sau lần chỉnh sửa mã nguồn cuối cùng trước khi kết luận hoàn thành (và chỉ commit/push GitHub Release `v2.0.4` khi người dùng yêu cầu hoặc đồng ý):

### 6.1. Điều kiện Build & Đóng gói
1. Chạy `powershell -ExecutionPolicy Bypass -File build.ps1 -RunTests`:
   - Cả 5 project (`LiveEngine`, `LiveWatchdog`, `LiveTool`, `Uninstall`, `Setup`) biên dịch đạt **`0 Warning(s)`, `0 Error(s)`**.
   - Xuất hiện tệp cài đặt hợp lệ [YoutubeLiveTool-Setup.exe](../dist/YoutubeLiveTool-Setup.exe) (và bản sao ở thư mục gốc), có **`FileVersion = 2.0.4.0`** và **`ProductVersion`** bắt đầu bằng `2.0.4`.
2. `LiveEngine.exe` vẫn build ở **`x86`**, không nạp `System.Xml.dll` trong danh sách assembly tham chiếu/tải thực tế.

### 6.2. Điều kiện Kiểm thử tự động (`tests\CoreTests`)
- Toàn bộ **56 test hiện có** + **6 test mới v2.0.4 (tổng ≥ 62 tests)** phải đạt **`0 failed` (`ExitCode = 0`)**, không bỏ qua (`skip`) hay nới lỏng assertion:
  1. **`UI.LiveRename_UpdatesAllViews_Without_Stopping_Engine`**: chạy thật `LiveEngine.exe` + `ffmpeg.exe` (`demo`), ghi nhận `EnginePid`, `FfmpegPid`, `sp.Dir`; gọi đổi tên khi đang phát → khẳng định từ chối tên rỗng / trùng luồng khác, giữ nguyên `EnginePid`, `FfmpegPid` và `sp.Dir` không đổi, cập nhật tức thì tên mới trên `StreamPopupForm` (`Text`, nhãn), `DetailsForm.Text`, và `StreamTable`.
  2. **`UI.Schedule_YoutubeGuidance_Dynamic_And_Rejects_Past_Start`**: kiểm chứng đủ 4 tổ hợp của `ScheduleEditor` sinh đúng chú thích **Auto-start / Auto-stop / DVR**, khẳng định `ValidateForEdit` chặn `OnceStart <= now` khi tạo/lưu lịch mới, đồng thời `ScheduleConfig.IsActive` vẫn hoạt động bình thường với lịch đang phát đã qua giờ bắt đầu.
  3. **`Media.Normalizer_ColorMatrix_Timescale90k_And_48kHz_Match`**: chuẩn hoá video 720p+ & playlist hỗn hợp `48 kHz` / `29.97 fps`; xác minh file đầu ra có `bt709` + `tv` color range, timescale `90000`, audio AAC (`>= 128k` / `192k`, `48 kHz`), `29.97 fps` không sai số, và kiểm tra lại toàn playlist đều đạt `Ok = true` + `Signature` trùng khớp 100% (0 vòng lặp lỗi).
  4. **`Media.Probe_Detects_TbnMismatch_OddRes_HighFps_And_FullRange`**: xác minh `MediaProbe` phát hiện đúng lệch `tbn` (`Timescale`), độ phân giải lẻ / > 4K, FPS > 60, bitrate nguồn vượt ngưỡng, và full-range `yuvj420p`.
  5. **`Data.DuplicateStreamKey_Detected_And_DPAPI_InvalidToken_Reported`**: tạo 2 luồng dùng chung 1 `StreamKey` → xác minh `FindDuplicateKeyStream` phát hiện đúng (không phân biệt thứ tự lưu); giả lập token Google Drive bị hỏng DPAPI (`"invalid-dpapi-cipher"`) → xác minh `GoogleConnected` trả `false` và UI nhận diện cần kết nối lại.
  6. **`Engine.BackupFailover_Sets_UsingBackupServer_In_Status`**: xác minh khi luồng failover sang `?backup=1`, `StreamStatus.UsingBackupServer == true` được tuần tự hoá đúng vào `status.json` và hiển thị trong tooltip UI; khi quay lại server chính hoặc stopped thì reset đúng.
- Các test kiểm định chỉ số dài hạn giữ nguyên ngưỡng nghiêm ngặt:
  - `Engine.X86_Memory_And_Zero_SystemXml`: `PrivateRAM < 16.0 MB`, không có `System.Xml`.
  - `Engine.Zero_Handle_And_Ram_Leak_Across_25_Restarts`: `Handle delta <= +15` và `PrivateRAM delta <= +2.5 MB` sau 25 lần restart `ffmpeg`.
  - `UI.Hint_Zero_Control_And_Form_Leak`: `0/200` Form còn sống sau GC, `GDI delta == 0` (hoặc `<= 2`), `USER delta == 0` (hoặc `<= 2`).
  - `UI.Audit_All_Forms_No_Button_Clipping`: `0` nút bị cắt hoặc chồng lấn trên cả 7 Form ở cả kích thước mặc định và `MinimumSize` (bao gồm các control mới trên `DetailsForm`, `ScheduleEditor`, `AddStreamDialog`).
  - `Install.Upgrade_ZeroDowntime_CleansLegacy_And_Preserves_Running_Stream`: `EnginePid` & `FfmpegPid` giữ nguyên `100%`, dọn sạch tệp rác cũ, `install.json` cập nhật lên `2.0.4`.

### 6.3. Điều kiện vệ sinh mã nguồn & môi trường
- `git status -uall --short` không chứa tệp tạm, tệp build lạc hay bí mật lộ ngoài ý muốn.
- Môi trường chạy thật trên máy dev (`%LocalAppData%\YoutubeLiveTool\app` và `D:\Old Tool\Live Tool\streams`) nguyên vẹn hoàn toàn.
