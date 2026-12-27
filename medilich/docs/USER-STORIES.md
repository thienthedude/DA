# Bộ User Stories Mở rộng — CareFlow v2 & v3 (`US-01` → `US-18`)

Tài liệu đặc tả 18 User Stories nâng cao đã được triển khai và kiểm chứng trong **CareFlow** (phục vụ báo cáo Đồ án Tốt nghiệp H01 — *Development of a Medical Appointment and Patient Management System with Intelligent Scheduling*), tuân thủ nghiêm ngặt kiến trúc 4 tầng (`Domain → Application → Infrastructure → Web`), quy tắc `BR-01`..`BR-06` và giới hạn không chẩn đoán y khoa (`PI 3.4`).

---

## 1. Tổng quan 4 Nhóm tính năng (Epics)

| Nhóm (Epic) | User Stories | Mục tiêu nghiệp vụ & trải nghiệm |
|---|---|---|
| **A. Bố cục Khoa học & Điều hướng** | `US-01`, `US-02`, `US-03` | Tối ưu luồng đọc F-Pattern 3 bước, loại bỏ thông tin lặp, chuẩn hóa không gian làm việc 3 vai trò và tìm kiếm toàn cục `Ctrl+K`. |
| **B. Hành trình Bệnh nhân** | `US-04`, `US-05`, `US-06`, `US-07` | Giữ khung giờ xuyên qua Đăng nhập, Phiếu hẹn QR offline & `.ics`, Danh bạ bác sĩ, Tra cứu bảo mật và Hàng chờ thông minh. |
| **C. Vận hành Bác sĩ & Quản trị** | `US-08`, `US-09`, `US-10` | Timeline theo ngày + xác nhận hàng loạt + tiếp đón, Hồ sơ Bệnh nhân 360° & tìm nhanh khi đặt hộ, Quản lý lịch nghỉ/chặn giờ (`BR-05`). |
| **D. Thời gian thực & Quy mô dữ liệu** | `US-11`, `US-12` | Trung tâm Chuông thông báo SignalR theo người dùng (không reload giật trang), Phân trang + Sắp xếp + Bộ lọc nhanh bảng Admin. |
| **E. Tiếp đón Phòng khám & Tự động hóa (v3)** | `US-13`, `US-14`, `US-15` | Quầy Check-in QR cấp số thứ tự tuần tự + Màn hình TV phòng chờ Real-Time, Background Worker nhắc lịch 24h/2h + Outbox, Hồ sơ người thân gia đình & Tái khám nhanh. |
| **F. Tối ưu Thuật toán, Bảo mật & Đóng gói (v3)** | `US-16`, `US-17`, `US-18` | 4 chiến lược trọng số `SchedulingMode` + Thanh phân rã điểm + Bản đồ nhiệt giờ cao điểm, Khóa chống Brute-Force + Đánh giá đón tiếp 1–5 sao + Sao lưu CSDL, và Docker Compose. |

---

## 2. Đặc tả chi tiết 12 User Stories

### US-01 — Cổng Đặt lịch Tối giản 3 Bước & Lọc Buổi Khám
- **Vai trò**: Khách / Bệnh nhân
- **Câu chuyện**: *Là người đặt lịch*, tôi muốn thấy quy trình 3 bước rõ ràng, thanh chọn nhanh 5 chuyên khoa kèm số chỗ trống, bộ lọc buổi (`Cả ngày / Sáng / Chiều`), dải 7 ngày nằm ngay trên kết quả và mục giải thích thuật toán thu gọn để chọn được khung giờ phù hợp dưới 30 giây.
- **Tệp triển khai**: `Home/Index.cshtml`, `CareFlow.Domain/SlotRanker.cs` (`DaySession`), `ScheduleUseCase.GetSpecialtySummariesAsync`.

### US-02 — Không gian Làm việc & Menu Tối giản Theo Vai trò
- **Vai trò**: Bệnh nhân / Bác sĩ / Quản trị viên
- **Câu chuyện**: *Là người dùng*, tôi muốn thanh điều hướng chỉ hiển thị đúng công cụ phục vụ vai trò của tôi (ẩn `API Docs` khỏi thanh chính Bệnh nhân) và có khung Sidebar nhất quán giữa các màn hình quản lý.
- **Tệp triển khai**: `Views/Shared/_Layout.cshtml`, `wwwroot/css/careflow.css`.

### US-03 — Bảng lệnh & Tìm kiếm Toàn cục (`Ctrl+K`)
- **Vai trò**: Quản trị viên / Bác sĩ / Bệnh nhân
- **Câu chuyện**: *Là người dùng đã đăng nhập*, tôi muốn nhấn `Ctrl+K` (hoặc nút Tìm nhanh) để tra ngay mã lịch `CF-...`, bệnh nhân, SĐT, bác sĩ hoặc chuyển nhanh trang theo đúng quyền hạn.
- **Tệp triển khai**: `QuickSearchUseCase`, `GET /api/v1/search/quick`, `careflow-ui.js`.

### US-04 — Giữ nguyên Khung giờ Đã chọn Qua Bước Đăng nhập / Đăng ký
- **Vai trò**: Khách → Bệnh nhân
- **Câu chuyện**: *Là khách chưa đăng nhập*, khi tôi bấm *"Đăng nhập để đặt"* vào một khung giờ cụ thể rồi đăng nhập xong, hệ thống tự động mở sẵn ngăn kéo xác nhận đúng khung giờ đó.
- **Tệp triển khai**: `Views/Home/_Slot.cshtml`, `wwwroot/js/careflow-ui.js` (`sessionStorage`).

### US-05 — Phiếu Hẹn Khám Điện tử (QR Offline), In nhanh & Xuất Lịch `.ics`
- **Vai trò**: Bệnh nhân / Bác sĩ / Quản trị viên
- **Câu chuyện**: *Là người bệnh hoặc lễ tân*, tôi muốn xem Phiếu hẹn khám có mã QR sinh hoàn toàn offline (SVG ISO/IEC 18004), in gọn trên 1 trang A5/A4 (`@media print`) và tải tệp lịch `.ics` chuẩn RFC 5545 kèm nhắc trước 30 phút.
- **Tệp triển khai**: `OfflineQrSvgGenerator.cs`, `CalendarIcsBuilder.cs`, `AppointmentsController` (`/Appointments/Ticket/{id}`, `/Appointments/Ics/{id}`), `Views/Appointments/Ticket.cshtml`.

### US-06 — Danh bạ Bác sĩ Công khai & Tra cứu Nhanh Mã Hẹn Bảo mật
- **Vai trò**: Khách / Bệnh nhân
- **Câu chuyện**: *Là bệnh nhân*, tôi muốn xem trang Đội ngũ Bác sĩ (`/Doctors`) với số khung trống 7 ngày tới, và tra cứu nhanh trạng thái lịch hẹn tại `/Lookup` bằng `Mã CF-... + 4 số cuối SĐT` mà vẫn ẩn thông tin nhạy cảm (`Nguyễn *** Anh`).
- **Tệp triển khai**: `PublicPortalController`, `ScheduleUseCase.GetPublicDoctorDirectoryAsync`, `BookingUseCase.PublicLookupAsync`, `Views/PublicPortal/*`.

### US-07 — Hàng chờ Thông minh (Smart Waitlist) Tự báo Real-Time
- **Vai trò**: Bệnh nhân
- **Câu chuyện**: *Là bệnh nhân*, khi ngày hoặc bác sĩ đã kín chỗ, tôi muốn đăng ký vào Hàng chờ thông minh (`/Appointments/Waitlist`); ngay khi có người hủy lịch (`BR-02`), hệ thống tự động tạo thông báo và đẩy chuông SignalR cho tôi đặt ngay.
- **Tệp triển khai**: `WaitlistEntryEntity`, `WaitlistUseCase`, `BookingUseCase.CancelBookingAsync`, `Views/Appointments/Waitlist.cshtml`.

### US-08 — Timeline Theo ngày Cho Bác sĩ, Xác nhận Hàng loạt & Tiếp đón
- **Vai trò**: Bác sĩ
- **Câu chuyện**: *Là bác sĩ*, tôi muốn lịch khám gom nhóm trực quan theo từng ngày (nổi bật *Hôm nay*), có nút *"Xác nhận nhanh tất cả lịch chờ trong ngày"* và nút đánh dấu *"Đã tiếp đón"* (`CheckedInAtUtc`, không phá vỡ 3 trạng thái `BR-02`).
- **Tệp triển khai**: `BookingUseCase.BatchConfirmDoctorVisitsAsync`, `BookingUseCase.CheckInVisitAsync`, `DoctorController`, `Views/Doctor/Schedule.cshtml`.

### US-09 — Hồ sơ Bệnh nhân 360° & Đặt hộ Có Tìm kiếm Nhanh
- **Vai trò**: Quản trị viên
- **Câu chuyện**: *Là quản trị viên/lễ tân*, tôi muốn bấm *"Hồ sơ 360°"* trên bất kỳ bệnh nhân nào để xem tổng quan số lượt xác nhận/chờ/tiếp đón/hủy và lịch sử hẹn trong Slide-Over Drawer, đồng thời lọc nhanh bệnh nhân theo Tên/SĐT ngay trong Booking Drawer.
- **Tệp triển khai**: `ClinicAdminUseCase.GetPatient360Async`, `GET /api/v1/admin/patients/{id}/summary`, `Views/Admin/Patients.cshtml`, `Views/Home/Index.cshtml`.

### US-10 — Quản lý Lịch nghỉ / Chặn khung giờ Đột xuất (`DoctorBlockout`)
- **Vai trò**: Bác sĩ / Quản trị viên
- **Câu chuyện**: *Là bác sĩ hoặc quản trị*, tôi muốn chặn nhanh khung giờ họp/nghỉ phép; hệ thống tự động kiểm tra `BR-05` để từ chối nếu có lịch hẹn đang giữ chỗ và ẩn khung đã chặn khỏi công cụ gợi ý.
- **Tệp triển khai**: `DoctorBlockoutEntity`, `BlockoutUseCase`, `SlotRanker.Suggest`, `Views/Doctor/Shifts.cshtml`, `Views/Admin/Shifts.cshtml`.

### US-11 — Trung tâm Thông báo Real-Time (Chuông Thông báo) Không Làm Gián đoạn
- **Vai trò**: Tất cả vai trò
- **Câu chuyện**: *Là người dùng*, tôi muốn nhận thông báo liên quan trực tiếp qua Chuông thông báo trên Topbar (nhóm SignalR `user:{id}`, có số chưa đọc, đánh dấu đã đọc) và chỉ thấy thanh gợi ý nhẹ thay vì bị tự động reload trang.
- **Tệp triển khai**: `NotificationEntity`, `NotificationUseCase`, `ScheduleHub`, `GET/POST /api/v1/notifications/*`, `careflow-ui.js`, `careflow-realtime.js`.

### US-12 — Phân trang Chuẩn, Sắp xếp Cột & Bộ lọc Nhanh Bảng Quản trị
- **Vai trò**: Quản trị viên
- **Câu chuyện**: *Là quản trị viên*, tôi muốn các bảng dữ liệu lớn (`Lịch hẹn`, `Bệnh nhân`, `Ca làm`, `Tài khoản`, `Nhật ký`) đều có phân trang rõ ràng, sắp xếp theo tiêu chí và thanh lọc nhanh 1 chạm (*Hôm nay*, *7 ngày tới*, *Chờ xác nhận*).
- **Tệp triển khai**: `PaginationModel`, `Views/Shared/_Pagination.cshtml`, `AdminController`, `BookingUseCase.GetAdminAppointmentsAsync`.

---

## 3. Đặc tả chi tiết 6 User Stories CareFlow v3 (`US-13` → `US-18`)

### US-13 — Quầy Check-in QR & Màn hình Gọi số Phòng chờ Real-Time (`/Staff/CheckIn`, `/QueueBoard`)
- **Vai trò**: Lễ tân / Bác sĩ / Quản trị viên / Bệnh nhân tại phòng chờ
- **Câu chuyện**: *Là nhân viên tiếp đón*, tôi muốn quét chuỗi QR (`CAREFLOW|CF-...|...`) hoặc nhập mã `CF-...` để cấp số thứ tự tuần tự theo từng phòng khám trong ngày (`#01`, `#02`,...) và đồng bộ ngay lập tức qua SignalR (`QueueChanged`) lên Màn hình TV phòng chờ (`/QueueBoard`) với tên bệnh nhân ẩn một phần và thời gian chờ ước lượng.
- **Tệp triển khai**: `TicketQrParser.cs`, `QueueEngine.cs`, `QueueUseCase`, `QueueController`, `Views/Queue/CheckIn.cshtml`, `Views/Queue/Board.cshtml`, `careflow-realtime.js`.

### US-14 — Tự động Nhắc lịch Khám Nền 24h / 2h & Hộp thư Outbox (`/Admin/Outbox`)
- **Vai trò**: Hệ thống nền / Quản trị viên / Bệnh nhân
- **Câu chuyện**: *Là quản trị viên*, tôi muốn hệ thống có `BackgroundService` định kỳ quét các lịch hẹn sắp diễn ra trong 24 giờ và 2 giờ tới để gửi nhắc lịch tự động (đảm bảo không gửi trùng nhờ ràng buộc duy nhất `(VisitId, ReminderType)`), lưu vết trong Hộp thư Outbox (`/Admin/Outbox`) kèm nút *"Quét & gửi nhắc lịch ngay"* để kiểm chứng trực tiếp.
- **Tệp triển khai**: `OutboxMessageEntity`, `OutboxUseCase`, `ReminderBackgroundService.cs`, `AdminController.Outbox`, `Views/Admin/Outbox.cshtml`.

### US-15 — Quản lý Hồ sơ Người thân & Hẹn Tái khám Nhanh (`/Account/Family`)
- **Vai trò**: Bệnh nhân / Bác sĩ
- **Câu chuyện**: *Là bệnh nhân*, tôi muốn quản lý danh sách hồ sơ người thân (Con, Bố/Mẹ, Vợ/Chồng) gắn `GuardianUserId` trên cùng tài khoản để đặt hộ lịch khám trực tiếp trong ngăn kéo xác nhận và theo dõi chung trong *Lịch hẹn của tôi* mà vẫn ngăn chặn triệt để IDOR giữa các tài khoản khác nhau. Đồng thời *Bác sĩ* có nút gợi ý hẹn tái khám 1 chạm (`+7 ngày`, `+14 ngày`, `+30 ngày`) ngay trên từng lịch hẹn.
- **Tệp triển khai**: `FamilyUseCase`, `BookingUseCase` (phạm vi người giám hộ), `AccountController.Family`, `Views/Account/Family.cshtml`, `Views/Home/Index.cshtml`, `Views/Doctor/Schedule.cshtml`.

### US-16 — 4 Chiến lược Xếp hạng Thông minh, Thanh Phân rã Điểm & Bản đồ Nhiệt Giờ Cao điểm
- **Vai trò**: Bệnh nhân / Quản trị viên
- **Câu chuyện**: *Là bệnh nhân*, tôi muốn chọn chiến lược gợi ý phù hợp nhu cầu (`Cân bằng 75/15/10`, `Sát giờ nhất 85/10/5`, `Bác sĩ ít chờ 45/45/10`, `Khám sớm nhất`) và xem trực quan thanh phân rã 3 thành phần điểm ngay trên từng thẻ khung giờ. *Là quản trị viên*, tôi muốn xem **Bản đồ nhiệt giờ cao điểm** (`Thứ 2..Chủ Nhật × 07:00..17:00`, SVG thuần) trên Dashboard để tối ưu phân bổ ca trực.
- **Tệp triển khai**: `SchedulingMode`, `SlotRanker.cs`, `AnalyticsUseCase.GetDashboardAsync`, `Views/Home/_Slot.cshtml`, `Views/Admin/Dashboard.cshtml`, `wwwroot/js/charts.js`.

### US-17 — Chống Brute-Force Đăng nhập, Đánh giá Dịch vụ Đón tiếp & Sao lưu CSDL (`/Admin/SystemTools`)
- **Vai trò**: Quản trị viên / Bệnh nhân / An toàn hệ thống
- **Câu chuyện**: Hệ thống tự động khóa đăng nhập 5 phút sau 5 lần sai liên tiếp trong cửa sổ trượt 5 phút (`LoginAttemptGuard`) và ghi `AuditLog` (`LOGIN_LOCKED`). Bệnh nhân sau khi đã check-in có thể đánh giá trải nghiệm đặt lịch & đón tiếp 1–5 sao (tuân thủ `PI 3.4`, tổng hợp trên Dashboard). Quản trị viên có thể tải bản sao lưu SQLite trực tuyến (`.db`) và khôi phục sạch dữ liệu mẫu PI 4.2 ở môi trường Development (`BR-06`).
- **Tệp triển khai**: `LoginAttemptGuard.cs`, `AuthUseCase`, `FeedbackUseCase`, `SystemToolsUseCase`, `Views/Appointments/Index.cshtml`, `Views/Admin/SystemTools.cshtml`.

### US-18 — Đóng gói Docker Compose & Tài liệu Kỹ thuật Chuẩn hóa
- **Vai trò**: Kỹ sư triển khai / Hội đồng nghiệm thu
- **Câu chuyện**: *Là người triển khai*, tôi muốn chạy toàn bộ ứng dụng bằng 1 lệnh `docker compose up --build` (hỗ trợ cả SQLite mặc định và profile `sqlserver` với SQL Server 2022) cùng bộ tài liệu kiến trúc, lược đồ CSDL và User Stories đồng bộ.
- **Tệp triển khai**: `Dockerfile`, `docker-compose.yml`, `.dockerignore`, `README.md`, `database/README.md`, `docs/USER-STORIES.md`.
