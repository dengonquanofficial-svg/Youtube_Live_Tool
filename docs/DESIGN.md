# LiveTool: quy tắc thiết kế

Giao diện phẳng, gọn, đồng nhất theo tinh thần **shadcn/ui**, nhưng vẽ bằng WinForms thuần (không thư viện ngoài), để nhẹ, chạy tốt trên máy yếu và Windows 7 trở lên, và treo được hàng tháng.

## 1. Nguyên tắc
1. **Phẳng.** Không đổ bóng, không gradient. Tách khối bằng viền 1px `border` và khoảng trắng.
2. **Ít chữ.** Mỗi nhãn tối đa vài từ. Mô tả dài đặt trong tooltip (biểu tượng ⓘ, hoặc rê chuột lên nút).
3. **Một màu nhấn.** Nút chính màu đen (`primary`). Màu sắc chỉ dùng cho **trạng thái** (chấm màu) và **cảnh báo**.
4. **An toàn trước, nhanh sau.** Mọi thao tác làm dừng hoặc xoá luồng phải có hộp xác nhận, và nút mặc định (Enter) luôn là **Huỷ**.
5. **Nhẹ.**
   - Mỗi cửa sổ chỉ có một timer 2 giây và chỉ đọc file `status.json`.
   - Cửa sổ thu nhỏ thì không vẽ lại.
   - Không có animation.

## 2. Màu (zinc)
| Token | Hex | Dùng cho |
|---|---|---|
| background / card | `#FFFFFF` | nền cửa sổ, thẻ |
| border | `#E4E4E7` | viền thẻ, đường kẻ bảng |
| muted | `#F4F4F5` | hover, mục đang chọn, nền header bảng |
| foreground | `#09090B` | chữ chính |
| muted-foreground | `#71717A` | chữ phụ, nhãn cột |
| primary | `#18181B` | nút chính (chữ trắng) |
| destructive | `#DC2626` | nút Xoá/Dừng trong hộp xác nhận, lỗi |
| warn bg / border | `#FEFCE8` / `#FDE68A` | thông báo cần chú ý |

**Trạng thái luồng**, hiển thị bằng chấm tròn 10px:

| Trạng thái | Màu |
|---|---|
| Đang phát | xanh lá `#16A34A` |
| Đang kết nối lại | vàng `#CA8A04` |
| Đang chuẩn bị | xanh dương `#2563EB` |
| Chờ lịch | tím `#7C3AED` |
| Lỗi | đỏ `#DC2626` |
| Đã dừng | xám đậm `#71717A` |
| Mất liên lạc | xám nhạt `#D4D4D8` |

## 3. Chữ
- **Font:** Segoe UI, có sẵn từ Windows 7.
- **Thân:** 9pt. Nhãn phụ: 8.25pt. Tiêu đề mục: 10pt Semibold. Tiêu đề cửa sổ: 13pt Semibold.
- **Số liệu** (FPS, bitrate…): Semibold.

## 4. Kích thước
| Thành phần | Kích thước |
|---|---|
| Bo góc | 6px cho thẻ, 5px cho nút |
| Nút | cao 28px; padding ngang 11px |
| Hàng bảng | cao 36px; header bảng 28px |
| Lề trang | 18px |
| Khoảng cách giữa các khối | 8px |
| Padding thẻ | 14 × 10px |
| Toggle | 44 × 22px; bật = primary, tắt = `#E4E4E7` |
| Ô nhập / ô chọn | cao 28px, bo 5px, viền `border`; focus viền `#A1A1AA`; sai dữ liệu viền đỏ |
| Checkbox / radio | 16px; chọn = nền/chấm primary |
| Cột nhãn trong form | 210px, ô nhập căn trái ngay sau nhãn (mọi hàng thẳng cột) |

## 5. Thành phần
- **Nút:**
  - Primary: nền đen, chữ trắng.
  - Secondary: nền trắng, viền `border`, hover `muted`.
  - Subtle: không viền, hover `muted`.
  - Danger: nền đỏ, chỉ dùng trong hộp xác nhận.
- **Bảng luồng** (màn chính), các cột theo thứ tự:
  `● | Tên luồng | FPS | Bitrate | Tốc độ | Thời gian phát | Tình trạng | Thao tác`.
  - Mỗi hàng là một luồng. Rê chuột lên hàng thì nền đổi sang `muted`. Nhấp đúp mở cửa sổ luồng.
  - Thao tác gồm **Mở** và **Xoá**. Xoá chỉ bật khi luồng đã dừng hẳn.
- **Ô nhập, ô chọn, ngày giờ, checkbox, radio, bảng video, thanh tiến độ, tooltip, menu:** dùng control vẽ phẳng trong `Ui/Inputs.cs`, không dùng control gốc của Windows (ComboBox, NumericUpDown, DateTimePicker, ProgressBar) để mọi pop-up cùng một kiểu. Tooltip nền đen chữ trắng.
- **Thời gian đã phát:** luôn dạng `d:hh:mm:ss` (ví dụ `12:03:15:09` = 12 ngày), chạy nhiều tháng vẫn đúng.
- **Cửa sổ luồng nhỏ** (mặc định), 300 × 178px để xếp được hàng chục cửa sổ trên màn hình.
  - Nội dung: tên, trạng thái, chế độ (Chạy ngay / Lên lịch), FPS / Bitrate / Tốc độ / Đã phát, bài đang phát, giờ bắt đầu/dừng hoặc lỗi; nút **Bắt đầu**, **Dừng**, **Chi tiết**. Chữ dài có tooltip đầy đủ.
  - Lần đầu mở tự xếp lưới; sau đó nhớ vị trí.
  - **Chi tiết** mở cửa sổ lớn có các trang Video, Lịch phát, Stream key, Nhật ký.
- **Hộp xác nhận:**
  - Tiêu đề là câu hỏi ngắn, ví dụ "Dừng luồng A?".
  - Một dòng hậu quả, một dòng chi tiết màu phụ.
  - Nút xác nhận màu đỏ nếu là thao tác dừng hoặc xoá. Nút mặc định là Huỷ.
- **Cảnh báo video:** chỉ cảnh báo, không chặn.
  - ✕ đỏ: định dạng mà RTMP không nhận (sẽ không phát được).
  - ⚠ vàng: lưu ý theo quy tắc trong Cài đặt chung.
  - Nội dung đầy đủ xem bằng tooltip.

## 6. Hành vi đóng / dừng
| Thao tác | Kết quả |
|---|---|
| X ở cửa sổ luồng (luồng đang chạy hoặc theo lịch) | Hỏi "Dừng luồng và đóng?". Xác nhận thì luồng ngắt kết nối hoàn toàn (ffmpeg thoát, engine thoát), rồi cửa sổ đóng. |
| X ở cửa sổ luồng (luồng đã dừng) | Đóng ngay. |
| _ (thu nhỏ) ở cửa sổ luồng | Cửa sổ xuống khay hệ thống (biểu tượng có chấm màu trạng thái), luồng vẫn phát. Bấm biểu tượng hoặc Mở ở màn chính để hiện lại. |
| X ở màn chính | Có luồng đang phát hoặc chờ lịch: hỏi xác nhận và cho biết bao nhiêu luồng vẫn tiếp tục chạy. Không có luồng nào: đóng hẳn ngay, không hỏi. Màn chính không bao giờ chạy ngầm: lịch phát do engine của từng luồng tự thực hiện. |
| Xoá ở màn chính | Chỉ khi luồng đã dừng hẳn. Xoá vĩnh viễn cả thư mục luồng: video, stream key, cấu hình, log. |

## 7. Lịch phát
Chỉ có 2 chế độ:

| Chế độ | Ý nghĩa |
|---|---|
| **Chạy ngay** | Bấm Bắt đầu (hoặc Tạo luồng) là phát. |
| **Lên lịch** | Đến thời điểm bắt đầu thì tự phát, sau đó giống hệt Chạy ngay. |

- **Dừng lúc** (tuỳ chọn, cho cả 2 chế độ): tới giờ đó luồng dừng hẳn, ngắt kết nối, chuyển sang Đã dừng và không tự bật lại. Bỏ trống thì phát vĩnh viễn.
- Trong khoảng phát, video luôn lặp liên tục (1 video hoặc playlist), không ngắt.
- Tạo luồng = kích hoạt luôn theo lịch đã chọn.
- Luồng Lên lịch đang chờ giờ bắt đầu: nút Bắt đầu đổi thành **Chạy ngay** (có hộp xác nhận "Chạy … ngay bây giờ?"); giờ dừng giữ nguyên.

## 8. Video
- Không có lựa chọn "Lặp 1 video / Playlist": 1 video thì lặp video đó; nhiều video thì phát hết lượt rồi lặp lại, cùng một kết nối.
- **Xáo ngẫu nhiên** (checkbox, chỉ bật được khi có từ 2 video): mỗi vòng một thứ tự ngẫu nhiên.
- Hàng trên của danh sách: Xáo ngẫu nhiên bên trái; **Google Drive** rồi **+ Thêm video** căn phải (Thêm video ở ngoài cùng bên phải).
- Cách đưa file vào luồng (Sao chép mặc định / Liên kết cứng / Di chuyển) nằm trong Cài đặt chung → Video.

## 9. Cập nhật phiên bản
Mở LiveTool.exe (bản chính hay Preview) là mọi luồng nhận LiveEngine/LiveView mới. Luồng đang chạy không bị ngắt: bản cũ được đổi tên `*.exe.old-*` và chạy tiếp, lần khởi động sau dùng bản mới; file cũ tự dọn khi thôi chạy.
