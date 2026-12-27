# Tài liệu Phân tích & Đặc tả Use Case Hệ thống CareFlow (Chuẩn PI 1.3)

Tài liệu này mô tả đầy đủ **32 Use Case (`UC-01` → `UC-32`)** phân thành **7 nhóm chức năng** cho **6 tác nhân**, bám sát 100% mã nguồn thực tế của **CareFlow** và đáp ứng đầy đủ tiêu chí **PI 1.3** trong Đề cương Đồ án tốt nghiệp `H01.DTC245340018`.

---

## 1. Danh sách 6 Tác nhân (Actors)

| STT | Tác nhân | Vai trò / Quyền hạn thực tế trong hệ thống |
|---|---|---|
| 1 | **Khách vãng lai (`Guest`)** | Người dùng chưa đăng nhập; được tìm khung giờ trống, xem danh bạ bác sĩ, tra cứu mã hẹn, xem Bảng gọi số phòng chờ, hỏi Trợ lý đặt lịch và đăng ký tài khoản. |
| 2 | **Bệnh nhân (`Patient`)** | Kế thừa quyền Khách vãng lai; được đặt lịch cho bản thân và người thân phụ thuộc, tải phiếu QR & lịch `.ics`, đổi/hủy lịch trước 2 tiếng, đăng ký danh sách chờ, xem/in Phiếu kết quả khám, đánh giá 5 sao và đặt tái khám 1 chạm. |
| 3 | **Lễ tân (`Receptionist`)** | Nhân viên quầy tiếp đón (`FrontDeskOrAdmin`); thực hiện tiếp đón 1 chạm / quét QR Camera & ảnh, cấp số thứ tự, tiếp đón khách vãng lai 1 bước, quản lý lịch hẹn, đặt lịch hộ và quản lý hồ sơ bệnh nhân; bị chặn (403) các trang quản trị hệ thống. |
| 4 | **Bác sĩ (`Doctor`)** | Quản lý lịch khám của chính mình (`DoctorOnly`): xác nhận đơn lẻ/hàng loạt, gọi bệnh nhân vào phòng, hoàn tất khám & ghi Phiếu kết quả, đánh dấu vắng mặt, quản lý ca làm việc & lịch nghỉ cá nhân. |
| 5 | **Quản trị viên (`Admin`)** | Toàn quyền quản trị phòng khám (`AdminOnly`): Dashboard thống kê, xuất CSV, quản trị Chuyên khoa, Bác sĩ, Ca làm việc, Hồ sơ bệnh nhân, Tài khoản 4 vai trò, Nhắc lịch tự động, Nhật ký thao tác, Sao lưu/Làm sạch/Nạp dữ liệu mẫu. |
| 6 | **Hệ thống tự động (`System / Timer`)** | Dịch vụ nền `ReminderBackgroundService` quét mỗi phút để phát nhắc lịch trước 24 giờ & 2 giờ, và `SignalR` đồng bộ thời gian thực tới các máy khách. |

---

## 2. Sơ đồ Use Case theo cụm (Mermaid)

### 2.1. Sơ đồ Use Case — Khách vãng lai & Bệnh nhân (Đặt lịch, Trợ lý & Hậu khám)

```mermaid
flowchart LR
    Guest(("Khách vãng lai"))
    Patient(("Bệnh nhân"))

    subgraph PublicPatient["Cổng Khách & Bệnh nhân"]
        UC01["UC-01: Đăng ký tài khoản"]
        UC02["UC-02: Đăng nhập & Chống dò mật khẩu"]
        UC04["UC-04/05: Hồ sơ cá nhân & Đổi mật khẩu"]
        UC06["UC-06: Tìm & Đề xuất lịch thông minh"]
        UC07["UC-07: Hỏi Trợ lý đặt lịch CareFlow"]
        UC08["UC-08: Xem danh bạ bác sĩ"]
        UC09["UC-09: Tra cứu mã lịch hẹn"]
        UC10["UC-10: Đặt lịch chống trùng đồng thời"]
        UC11["UC-11: Xem lịch sử, Phiếu QR & Lịch .ics"]
        UC12["UC-12: Đổi giờ / Đổi bác sĩ (trước 2h)"]
        UC13["UC-13: Hủy lịch hẹn (trước 2h)"]
        UC14["UC-14: Danh sách chờ chỗ trống (Waitlist)"]
        UC15["UC-15: Hồ sơ người thân & Đặt khám hộ"]
        UC16["UC-16: Xem/In Phiếu kết quả, Đánh giá 5★ & Tái khám"]
        UC20["UC-20: Xem Bảng gọi số phòng chờ"]
    end

    Guest --> UC01
    Guest --> UC02
    Guest --> UC06
    Guest --> UC07
    Guest --> UC08
    Guest --> UC09
    Guest --> UC20

    Patient --> UC02
    Patient --> UC04
    Patient --> UC06
    Patient --> UC07
    Patient --> UC10
    Patient --> UC11
    Patient --> UC12
    Patient --> UC13
    Patient --> UC14
    Patient --> UC15
    Patient --> UC16
    Patient --> UC20

    UC10 -.->|include| UC06
    UC13 -.->|extend: báo chỗ trống| UC14
```

### 2.2. Sơ đồ Use Case — Lễ tân & Bác sĩ (Vận hành phòng khám khép kín)

```mermaid
flowchart LR
    Reception(("Lễ tân"))
    Doctor(("Bác sĩ"))

    subgraph ClinicOps["Quầy Tiếp đón & Phòng khám"]
        UC10b["UC-10: Đặt lịch hộ bệnh nhân"]
        UC17["UC-17: Tiếp đón QR (1 chạm / Camera / Ảnh) & Cấp STT"]
        UC18["UC-18: Tiếp đón nhanh Khách vãng lai (Walk-in)"]
        UC19["UC-19: Đánh dấu Vắng mặt (No-show)"]
        UC20b["UC-20: Màn hình TV gọi số & Chuông báo"]
        UC21["UC-21: Xem lịch khám & Xác nhận (đơn/hàng loạt)"]
        UC22["UC-22: Gọi bệnh nhân vào phòng khám"]
        UC23["UC-23: Hoàn tất khám & Ghi/Sửa Phiếu kết quả"]
        UC24["UC-24: Quản lý Ca làm việc & Lịch nghỉ cá nhân"]
        UC27b["UC-27: Quản lý Hồ sơ bệnh nhân"]
    end

    Reception --> UC10b
    Reception --> UC17
    Reception --> UC18
    Reception --> UC19
    Reception --> UC20b
    Reception --> UC27b

    Doctor --> UC17
    Doctor --> UC19
    Doctor --> UC21
    Doctor --> UC22
    Doctor --> UC23
    Doctor --> UC24
```

### 2.3. Sơ đồ Use Case — Quản trị viên & Hệ thống tự động

```mermaid
flowchart LR
    Admin(("Quản trị viên"))
    Sys(("Hệ thống tự động"))

    subgraph AdminOps["Quản trị hệ thống & Tự động hóa"]
        UC25["UC-25: Quản lý Chuyên khoa"]
        UC26["UC-26: Quản lý Bác sĩ"]
        UC27["UC-27: Quản lý Hồ sơ Bệnh nhân"]
        UC28["UC-28: Quản lý Ca làm việc toàn viện & Chặn giờ"]
        UC29["UC-29: Quản lý Tài khoản 4 vai trò (Khóa/Reset MK)"]
        UC30["UC-30: Thống kê Dashboard & Xuất báo cáo CSV"]
        UC31["UC-31: Nhắc lịch tự động 24h/2h & Thông báo"]
        UC32["UC-32: Nhật ký thao tác, Sao lưu .db & Dữ liệu sạch/mẫu"]
    end

    Admin --> UC25
    Admin --> UC26
    Admin --> UC27
    Admin --> UC28
    Admin --> UC29
    Admin --> UC30
    Admin --> UC31
    Admin --> UC32
    Sys --> UC31
```

---

## 3. Danh mục đầy đủ 32 Use Case (Đối chiếu mã nguồn thực tế)

| Mã UC | Tên Use Case | Tác nhân | Route / Endpoint chính | Thành phần Application / Domain |
|---|---|---|---|---|
| **UC-01** | Đăng ký tài khoản bệnh nhân | Khách | `GET/POST /Account/Register` | `IAuthUseCase.RegisterPatientAsync` |
| **UC-02** | Đăng nhập & Chống dò mật khẩu | Tất cả | `GET/POST /Account/Login` | `IAuthUseCase.AuthenticateAsync`, `LoginAttemptGuard` |
| **UC-03** | Đăng xuất | Đã đăng nhập | `POST /Account/Logout` | `AccountController.Logout` |
| **UC-04** | Xem & Cập nhật hồ sơ cá nhân | Đã đăng nhập | `GET /Account/Profile`, `POST /Account/UpdateProfile` | `IAuthUseCase.UpdateOwnProfileAsync` |
| **UC-05** | Đổi mật khẩu cá nhân | Đã đăng nhập | `POST /Account/ChangePassword` | `IAuthUseCase.ChangePasswordAsync` |
| **UC-06** | Tìm kiếm & Đề xuất khung giờ thông minh | Khách, BN, Lễ tân, Admin | `GET /`, `GET /api/v1/schedule/slots` | `IScheduleUseCase.SuggestSlotsAsync`, `SlotRanker` |
| **UC-07** | Hỏi đáp & Gợi ý giờ trống với Trợ lý CareFlow | Khách, BN | `POST /api/v1/assistant/chat` | `IChatAssistantUseCase`, `SchedulingAssistantPolicy`, `GeminiRestClient` |
| **UC-08** | Xem danh bạ bác sĩ & khung trống 7 ngày | Tất cả | `GET /Doctors` | `IScheduleUseCase.GetPublicDoctorDirectoryAsync` |
| **UC-09** | Tra cứu mã lịch hẹn công khai | Tất cả | `GET/POST /Lookup`, `GET /api/v1/lookup` | `IBookingUseCase.PublicLookupAsync` |
| **UC-10** | Đặt lịch khám chống trùng đồng thời | BN, Lễ tân, Admin | `POST /Appointments/Book`, `POST /api/v1/bookings` | `IBookingUseCase.CreateBookingAsync`, `KeyedAsyncLock` |
| **UC-11** | Xem lịch sử hẹn, Phiếu QR & Tải lịch `.ics` | BN, Lễ tân, BS, Admin | `GET /Appointments`, `/Appointments/Ticket/{id}`, `/Ics/{id}` | `OfflineQrSvgGenerator`, `CalendarIcsBuilder` |
| **UC-12** | Đổi giờ / Đổi bác sĩ lịch hẹn | BN, Lễ tân, Admin | `GET/POST /Appointments/Reschedule/{id}` | `IBookingUseCase.RescheduleBookingAsync`, `BookingPolicy` |
| **UC-13** | Hủy lịch hẹn & Giải phóng khung giờ | BN, Lễ tân, BS, Admin | `POST /Appointments/Cancel`, `/Doctor/CancelVisit`, `/Admin/CancelVisit` | `IBookingUseCase.CancelBookingAsync`, `IWaitlistUseCase` |
| **UC-14** | Đăng ký & Hủy Danh sách chờ (Waitlist) | BN | `GET /Appointments/Waitlist`, `JoinWaitlist`, `CancelWaitlist` | `IWaitlistUseCase` |
| **UC-15** | Quản lý Hồ sơ người thân & Đặt khám hộ | BN | `GET /Account/Family`, `Create/Update/DeleteDependent` | `IFamilyUseCase` |
| **UC-16** | Xem/In Phiếu kết quả, Đánh giá 5★ & Đặt tái khám | BN, BS, Admin | `GET /Appointments/Summary/{id}`, `POST /Appointments/SubmitFeedback` | `IFeedbackUseCase`, `BookingPolicy.CanSubmitFeedback` |
| **UC-17** | Tiếp đón tại quầy (1 chạm / Camera QR / Ảnh QR) & Cấp STT | Lễ tân, BS, Admin | `GET/POST /Staff/CheckIn`, `POST /api/v1/queue/checkin` | `IQueueUseCase.CheckInByCodeAsync`, `QueueEngine`, `careflow-qr.js` |
| **UC-18** | Tiếp đón nhanh Khách vãng lai (Walk-in 1 bước) | Lễ tân, Admin | `POST /Staff/WalkInCheckIn` | `IQueueUseCase.WalkInFastCheckInAsync` |
| **UC-19** | Đánh dấu bệnh nhân Vắng mặt (No-show) | Lễ tân, BS, Admin | `POST /Staff/MarkNoShow`, `/Doctor/MarkNoShow`, `/Admin/MarkNoShow` | `IQueueUseCase.MarkNoShowAsync` |
| **UC-20** | Màn hình TV gọi số phòng chờ trực tiếp & Chuông báo | Tất cả | `GET /QueueBoard`, `GET /api/v1/queue/board` | `IQueueUseCase.GetLiveQueueBoardAsync`, `ScheduleHub` |
| **UC-21** | Xem lịch khám & Xác nhận lịch (đơn / hàng loạt) | BS, Lễ tân, Admin | `GET /Doctor/Schedule`, `ConfirmVisit`, `BatchConfirmDay` | `IBookingUseCase.ConfirmBookingAsync`, `BatchConfirmDoctorVisitsAsync` |
| **UC-22** | Gọi bệnh nhân vào phòng khám | BS, Admin | `POST /Doctor/CallIntoRoom` | `IQueueUseCase.CallPatientIntoRoomAsync` |
| **UC-23** | Hoàn tất ca khám & Ghi/Sửa Phiếu kết quả | BS, Admin | `POST /Doctor/CompleteVisit`, `POST /Doctor/UpdateSummary` | `IQueueUseCase.CompleteVisitAsync`, `UpdateClinicalSummaryAsync` |
| **UC-24** | Quản lý Ca làm việc & Lịch nghỉ bác sĩ | BS | `GET /Doctor/Shifts`, `CreateShift`, `CreateBulkShifts`, `CreateBlockout` | `IClinicAdminUseCase`, `IBlockoutUseCase` |
| **UC-25** | Quản lý Chuyên khoa (CRUD) | Admin | `GET /Admin/Specialties`, `Create/Update/DeleteSpecialty` | `IClinicAdminUseCase` |
| **UC-26** | Quản lý Bác sĩ & Cấp tài khoản bác sĩ | Admin | `GET /Admin/Doctors`, `Create/UpdateDoctor` | `IClinicAdminUseCase` |
| **UC-27** | Quản lý Hồ sơ Bệnh nhân & Xem lịch sử khám | Lễ tân, Admin | `GET /Admin/Patients`, `Create/UpdatePatient`, `GET /api/v1/admin/patients/{id}/summary` | `IClinicAdminUseCase.GetPatient360Async` |
| **UC-28** | Quản lý Ca làm việc toàn viện & Chặn khung giờ | Admin | `GET /Admin/Shifts`, `CreateBulkShifts`, `Update/DeleteShift`, `CreateBlockout` | `IClinicAdminUseCase`, `BookingPolicy.CanDeleteShift` |
| **UC-29** | Quản lý Tài khoản 4 vai trò (Khóa/Mở, Đặt lại MK) | Admin | `GET /Admin/Users`, `ToggleUserEnabled`, `ResetUserPassword` | `IClinicAdminUseCase` |
| **UC-30** | Thống kê Dashboard thời gian thực & Xuất Excel CSV | Admin | `GET /Admin/Dashboard`, `GET /Admin/ExportCsv` | `IAnalyticsUseCase` |
| **UC-31** | Nhắc lịch tự động 24h/2h, Trung tâm thông báo & Tìm nhanh `Ctrl+K` | Hệ thống, Admin, Đã ĐN | `ReminderBackgroundService`, `/Admin/Outbox`, `/api/v1/notifications`, `/api/v1/search/quick` | `IOutboxUseCase`, `INotificationUseCase`, `IQuickSearchUseCase` |
| **UC-32** | Nhật ký thao tác, Sao lưu `.db`, Dữ liệu sạch/mẫu & API Docs | Admin | `/Admin/AuditLogs`, `/Admin/SystemTools`, `DownloadBackup`, `ClearOperationalData`, `ResetDemoData`, `/api/docs` | `IAuditLogUseCase`, `ISystemToolsUseCase` |

---

## 4. Đặc tả chi tiết 13 Use Case trọng tâm (Chuẩn Chương 2 Báo cáo ĐATN)

### UC-02: Đăng nhập & Xác thực phân quyền
- **Tác nhân chính**: Khách vãng lai (để trở thành Bệnh nhân / Lễ tân / Bác sĩ / Quản trị viên).
- **Tiền điều kiện**: Người dùng có tài khoản đang hoạt động (`IsEnabled = true`).
- **Luồng sự kiện chính**:
  1. Người dùng truy cập `/Account/Login`, nhập `Tên đăng nhập` và `Mật khẩu`, chọn *"Ghi nhớ đăng nhập"* (tùy chọn) và bấm **Đăng nhập**.
  2. Hệ thống kiểm tra bộ đếm giới hạn thử sai (`LoginAttemptGuard`).
  3. Hệ thống tìm tài khoản theo `UserName`, kiểm tra trạng thái `IsEnabled` và đối chiếu mật khẩu bằng `PasswordHasher` (PBKDF2).
  4. Xác thực thành công: xóa bộ đếm lỗi, cấp Cookie xác thực `HttpOnly` chứa Claims (`UserId`, `Role`, `DoctorId`/`PatientId`).
  5. Chuyển hướng theo vai trò: `Admin → /Admin/Dashboard`, `Receptionist → /Staff/CheckIn`, `Doctor → /Doctor/Schedule`, `Patient → /` (hoặc `returnUrl` cục bộ hợp lệ).
- **Luồng thay thế**:
  - *A1 (Môi trường Development)*: Người dùng chọn nhanh 1 trong 4 vai trò mẫu (`patient01`, `reception01`, `doctor01`, `admin`).
- **Luồng ngoại lệ**:
  - *E1*: Sai mật khẩu/tên đăng nhập quá ngưỡng → `LoginAttemptGuard` tạm khóa thử đăng nhập và báo thời gian chờ.
  - *E2*: Tài khoản đã bị Quản trị viên vô hiệu hóa → từ chối đăng nhập và hiển thị thông báo rõ ràng.
- **Hậu điều kiện**: Phiên làm việc được thiết lập an toàn; các route ngoài vai trò sẽ trả về `403 / AccessDenied`.

---

### UC-06: Tìm kiếm & Đề xuất khung giờ thông minh (Intelligent Scheduling)
- **Tác nhân chính**: Khách vãng lai, Bệnh nhân (và Lễ tân / Admin khi đặt lịch hộ).
- **Tiền điều kiện**: Phòng khám có dữ liệu Chuyên khoa, Bác sĩ đang hoạt động và Ca làm việc.
- **Luồng sự kiện chính**:
  1. Người dùng truy cập trang chủ `/`, chọn **Chuyên khoa**, **Bác sĩ** (tùy chọn), **Ngày khám**, **Buổi khám** (`Cả ngày / Sáng / Chiều`), **Giờ ưu tiên** và **Chế độ sắp xếp** (*Gợi ý tốt nhất / Đúng giờ nhất / Ít phải chờ / Khám sớm nhất*).
  2. Hệ thống tải danh sách Ca làm việc, Lịch hẹn đang giữ chỗ (`Pending | Confirmed | InProgress`) và Lịch nghỉ (`DoctorBlockout`).
  3. `SlotRanker.Suggest` sinh lưới khung giờ theo thời lượng từng ca, loại bỏ khung giờ đã qua (`UTC+7`), khung trùng lịch và khung trùng lịch nghỉ.
  4. Với mỗi khung giờ hợp lệ, thuật toán chấm điểm `MatchScore` (0–100) dựa trên 3 yếu tố: độ sát giờ ưu tiên, tỷ lệ khung trống của bác sĩ trong ngày (cân bằng tải), và độ thuận tiện theo buổi khám.
  5. Hệ thống xếp hạng giảm dần theo điểm và hiển thị danh sách khung giờ kèm `% phù hợp`, nhãn giải thích tiếng Việt ngắn gọn và số chỗ trống 7 ngày kế tiếp.
- **Luồng thay thế**:
  - *A1 (Ngày chọn hết chỗ)*: `SlotRanker.SuggestWithFallback` tự động quét 7 ngày tiếp theo và gợi ý tối đa 3 khung giờ trống gần nhất, đồng thời hiển thị nút **Nhận thông báo khi có chỗ trống (Waitlist)**.
- **Luồng ngoại lệ**:
  - *E1*: Chuyên khoa không hợp lệ hoặc ngày khám trong quá khứ → hiển thị thông báo kiểm tra tiêu chí tìm kiếm.
- **Hậu điều kiện**: Người dùng nhận danh sách khung giờ nhất quán, chính xác và sẵn sàng chuyển sang `UC-10`.

---

### UC-07: Hỏi đáp & Gợi ý khung giờ với Trợ lý đặt lịch CareFlow
- **Tác nhân chính**: Khách vãng lai, Bệnh nhân.
- **Tiền điều kiện**: Người dùng đang ở cổng Khách/Bệnh nhân (không phải `/QueueBoard`).
- **Luồng sự kiện chính**:
  1. Người dùng bấm nút nổi **Trợ lý đặt lịch** và nhập câu hỏi tự nhiên (hoặc chọn 1 trong 4 câu hỏi gợi ý nhanh).
  2. API `POST /api/v1/assistant/chat` kiểm tra hợp lệ đầu vào (1–500 ký tự) và giới hạn tần suất (`15 lượt/phút/người dùng`).
  3. `SchedulingAssistantPolicy` kiểm tra ranh giới y khoa (`PI 3.4`): xác nhận câu hỏi không yêu cầu chẩn đoán hay kê đơn thuốc.
  4. `AssistantQueryExtractor` trích xuất chuyên khoa, bác sĩ, ngày, buổi, giờ ưu tiên và gọi `IScheduleUseCase.SuggestSlotsAsync` lấy tối đa 3 khung giờ trống **thật** từ `SlotRanker`.
  5. Nếu đã cấu hình `GEMINI_API_KEY`, `GeminiRestClient` gửi ngữ cảnh phòng khám thật tới `gemini-2.5-flash` (qua header `x-goog-api-key`) để sinh câu trả lời tiếng Việt tự nhiên.
  6. Giao diện hiển thị câu trả lời kèm **thẻ khung giờ trống thật** (bác sĩ, phòng, `% phù hợp`) có nút **Chọn khung giờ này →** đi thẳng tới trang lọc đã điền sẵn tham số.
- **Luồng thay thế**:
  - *A1 (Chưa có API Key / Mất mạng / Hết quota)*: Hệ thống tự động chuyển mượt sang chế độ dự phòng nội bộ (`Mode = "offline"`), vẫn trả lời chính xác và hiển thị đầy đủ thẻ khung giờ thật từ `SlotRanker`.
- **Luồng ngoại lệ**:
  - *E1 (Hỏi chẩn đoán bệnh / kê đơn thuốc)*: Bị chặn ngay tại `SchedulingAssistantPolicy` trước khi gọi Gemini (`GuardrailTriggered = true`), trợ lý từ chối lịch sự, nhắc ranh giới chỉ hỗ trợ đặt lịch và đính kèm khung giờ chuyên khoa phù hợp để đi khám bác sĩ.
  - *E2 (Gửi quá nhanh)*: Trả HTTP `429 TooManyRequests` kèm số giây cần chờ.
- **Hậu điều kiện**: Người dùng nhận thông tin đặt lịch chính xác mà không sinh dữ liệu chat rác vào CSDL (`sessionStorage` tạm thời).

---

### UC-10: Đặt lịch khám chống trùng đồng thời
- **Tác nhân chính**: Bệnh nhân, Lễ tân, Quản trị viên.
- **Tiền điều kiện**: Đã đăng nhập và đã chọn một khung giờ từ `UC-06`.
- **Luồng sự kiện chính**:
  1. Người dùng bấm **Đặt lịch ngay**, xem tóm tắt khung giờ trong ngăn kéo xác nhận, chọn hồ sơ người khám (bản thân / người thân phụ thuộc / bệnh nhân đặt hộ nếu là Lễ tân hoặc Admin), nhập ghi chú lý do khám và bấm **Xác nhận đặt lịch**.
  2. `BookingUseCase.CreateBookingAsync` khóa độc quyền bằng `KeyedAsyncLock` theo khóa đã sắp xếp `(doctor:{id}, doctor:{id}:{day})` và mở giao dịch `Serializable` (có `UPDLOCK, HOLDLOCK` trên SQL Server).
  3. Hệ thống kiểm tra lại: ca làm việc hợp lệ, khung giờ chưa qua, không trùng lịch đang giữ chỗ của bác sĩ, không trùng lịch nghỉ `DoctorBlockout`, và bệnh nhân không trùng lịch khác cùng khung giờ.
  4. Hệ thống sinh mã đặt hẹn duy nhất `CF-yyyyMMdd-XXXX`, lưu bản ghi `Visit` (`Pending` với bệnh nhân tự đặt, hoặc `Confirmed` nếu Lễ tân/Admin chọn xác nhận ngay), ghi `AuditLog`, tạo thông báo nội bộ và phát sự kiện `SignalR`.
  5. Chuyển người dùng sang trang **Phiếu hẹn mã QR** (`/Appointments/Ticket/{id}`).
- **Luồng ngoại lệ**:
  - *E1 (Đặt trùng đồng thời — Race Condition)*: Người thứ hai vào khóa sau sẽ phát hiện khung giờ vừa bị giữ, giao dịch rollback an toàn và trả thông báo lỗi rõ ràng kèm đề xuất chọn khung khác.
- **Hậu điều kiện**: Lịch hẹn được lưu toàn vẹn, khung giờ đó lập tức bị loại khỏi danh sách trống cho mọi người dùng khác.

---

### UC-12: Đổi giờ / Đổi bác sĩ lịch hẹn
- **Tác nhân chính**: Bệnh nhân, Lễ tân, Quản trị viên.
- **Tiền điều kiện**: Lịch hẹn tồn tại, thuộc quyền quản lý của tác nhân và đang ở trạng thái `Pending` hoặc `Confirmed`.
- **Luồng sự kiện chính**:
  1. Người dùng chọn **Đổi lịch** tại `/Appointments/Reschedule/{id}`.
  2. Hệ thống kiểm tra chính sách `BookingPolicy.CanReschedule` (với Bệnh nhân bắt buộc trước giờ khám tối thiểu **2 tiếng**).
  3. Hệ thống gợi ý các khung giờ trống thay thế thông qua `SlotRanker`; người dùng chọn khung mới và xác nhận.
  4. Trong giao dịch khóa đồng thời (khóa cả bác sĩ cũ và bác sĩ mới theo thứ tự ID để chống deadlock) kèm đối chiếu `ConcurrencyStamp`, hệ thống kiểm tra khung mới còn trống rồi cập nhật `DoctorId`, `ShiftId`, `Start`, `End` và `UpdatedAtUtc`.
  5. Ghi `AuditLog`, thông báo `SignalR` và kích hoạt kiểm tra danh sách chờ cho khung giờ cũ vừa được giải phóng.
- **Luồng ngoại lệ**:
  - *E1 (Còn dưới 2 giờ trước giờ khám với Bệnh nhân)*: Từ chối đổi lịch và hướng dẫn liên hệ quầy lễ tân.
  - *E2 (Khung mới vừa bị người khác đặt hoặc lịch vừa bị thay đổi đồng thời)*: Giữ nguyên 100% lịch hẹn cũ, không làm mất lịch của bệnh nhân.
- **Hậu điều kiện**: Lịch hẹn chuyển sang khung mới nguyên tử; khung cũ được mở lại.

---

### UC-13: Hủy lịch hẹn & Tự động thông báo danh sách chờ
- **Tác nhân chính**: Bệnh nhân, Lễ tân, Bác sĩ, Quản trị viên.
- **Tiền điều kiện**: Lịch hẹn ở trạng thái `Pending` hoặc `Confirmed` (chưa `InProgress`, `Completed`, `NoShow`, `Cancelled`).
- **Luồng sự kiện chính**:
  1. Người dùng bấm **Hủy lịch**, nhập lý do hủy (tùy chọn) và xác nhận.
  2. Hệ thống kiểm tra `BookingPolicy.CanCancel` (Bệnh nhân phải trước giờ khám tối thiểu 2 tiếng) và `ConcurrencyStamp`.
  3. Cập nhật `Status = Cancelled`, lưu `CancelReason`, `UpdatedAtUtc` và ghi `AuditLog`.
  4. `WaitlistUseCase.NotifyMatchingWaitersAsync` tìm các bệnh nhân đang đăng ký chờ đúng chuyên khoa/ngày/buổi để gửi thông báo thời gian thực *"Vừa có chỗ trống mới"*.
  5. Phát `SignalR` cập nhật số khung trống trên trang chủ.
- **Luồng ngoại lệ**:
  - *E1*: Lịch đã vào khám (`InProgress`) hoặc hoàn tất (`Completed`) → từ chối hủy.
- **Hậu điều kiện**: Khung giờ được giải phóng ngay lập tức và người trong danh sách chờ nhận thông báo.

---

### UC-16: Xem/In Phiếu kết quả khám, Đánh giá 5 sao & Đặt tái khám 1 chạm
- **Tác nhân chính**: Bệnh nhân (và Bác sĩ / Quản trị viên có quyền xem/sửa kết quả).
- **Tiền điều kiện**: Lịch hẹn đã đạt trạng thái `Completed` sau `UC-23`.
- **Luồng sự kiện chính**:
  1. Từ `/Appointments`, bệnh nhân thấy thanh tiến trình 4 bước đạt **Hoàn tất** và bấm **Xem phiếu kết quả** (`/Appointments/Summary/{id}`).
  2. Hệ thống xác minh quyền sở hữu (chống IDOR) và hiển thị Phiếu kết quả khám gồm: thông tin bệnh nhân, bác sĩ, thời gian khám/hoàn tất, **Chẩn đoán**, **Lời dặn & Đơn thuốc tóm tắt** và **Ngày đề xuất tái khám** (nếu có).
  3. Bệnh nhân có thể bấm **In phiếu kết quả** (định dạng `@media print` gọn sạch).
  4. Nếu chưa đánh giá, bệnh nhân chọn số sao (1–5) + nhận xét ngắn và gửi `POST /Appointments/SubmitFeedback`.
  5. Nếu bác sĩ có đề xuất `FollowUpDate`, bệnh nhân bấm **Đặt lịch tái khám ngay →** để mở trang `/` đã điền sẵn đúng Chuyên khoa, Bác sĩ và Ngày tái khám.
- **Luồng ngoại lệ**:
  - *E1*: Lịch chưa hoàn tất → chuyển hướng về Phiếu QR kèm thông báo thân thiện.
  - *E2*: Bệnh nhân khác cố truy cập ID không thuộc mình → trả `403 / AccessDenied`.
- **Hậu điều kiện**: Đánh giá được ghi nhận vào KPI *"Hài lòng đón tiếp"* trên Dashboard quản trị.

---

### UC-17: Tiếp đón tại quầy (1 chạm / Camera QR / Ảnh QR) & Cấp số thứ tự
- **Tác nhân chính**: Lễ tân (và Bác sĩ / Quản trị viên).
- **Tiền điều kiện**: Có lịch hẹn hợp lệ ở trạng thái `Pending` hoặc `Confirmed` chưa bị hủy/vắng mặt.
- **Luồng sự kiện chính**:
  1. Lễ tân mở `/Staff/CheckIn`, sử dụng 1 trong 3 cách:
     - Bấm nút 1 chạm **Tiếp đón ngay** trên bảng *"Lịch hẹn hôm nay chờ tiếp đón"* (có bộ lọc không dấu tiếng Việt);
     - Bấm **Mở camera quét QR** để quét trực tiếp mã QR từ phiếu hẹn của bệnh nhân;
     - Bấm **Quét từ ảnh phiếu QR** (PNG/JPG/SVG) hoặc nhập tay mã `CF-...`.
  2. `QueueUseCase.CheckInByCodeAsync` khóa theo phòng khám & ngày (`queue:{room}:{day}`), xác thực mã hẹn, tự chuyển `Pending → Confirmed`, tính số thứ tự tiếp theo (`#01`, `#02`, ...) bằng `QueueEngine.ComputeNextQueueNumber` và lưu `CheckedInAtUtc`.
  3. Ghi `AuditLog`, phát sự kiện `QueueChanged` (`CHECKED_IN`) qua SignalR lên `/QueueBoard` và hiển thị biên nhận số thứ tự lớn trên màn hình Lễ tân.
- **Luồng thay thế**:
  - *A1 (Mã đã được tiếp đón trước đó)*: Trả lại đúng số thứ tự đã cấp kèm thông báo *"Phiếu hẹn đã được tiếp đón trước đó"* (tính lũy đẳng — không cấp trùng số mới).
- **Luồng ngoại lệ**:
  - *E1*: Mã không tồn tại hoặc lịch đã hủy/hoàn tất/vắng mặt → báo lỗi cụ thể.
  - *E2*: Thiết bị không có webcam → `careflow-qr.js` báo thông điệp rõ ràng và hướng dẫn dùng nút **Quét từ ảnh phiếu QR**.
- **Hậu điều kiện**: Bệnh nhân có số thứ tự chính thức và xuất hiện trên `/QueueBoard` ở trạng thái chờ vào phòng.

---

### UC-18: Tiếp đón nhanh Khách vãng lai (Walk-in 1 bước)
- **Tác nhân chính**: Lễ tân, Quản trị viên.
- **Tiền điều kiện**: Chuyên khoa được chọn còn ít nhất 1 khung giờ trống trong ngày hôm nay.
- **Luồng sự kiện chính**:
  1. Tại `/Staff/CheckIn`, lễ tân bấm **+ Tiếp đón khách vãng lai**.
  2. Chọn bệnh nhân đã có hồ sơ (lọc không dấu) **hoặc** chuyển tab *"Khách mới đến lần đầu"* nhập nhanh Họ tên, Số điện thoại, Giới tính.
  3. Chọn Chuyên khoa (và tùy chọn Bác sĩ), nhập lý do khám ngắn và bấm **Tạo lịch & Cấp số thứ tự ngay**.
  4. `QueueUseCase.WalkInFastCheckInAsync` tìm khung giờ gần nhất còn trống trong ngày hôm nay bằng `SlotRanker`, mở giao dịch `Serializable` với khóa sắp xếp `(doctor, queue)`, tạo bệnh nhân mới (nếu cần), tạo `Visit` trạng thái `Confirmed`, tự tiếp đón & cấp STT `#XX` trong **1 giao dịch nguyên tử**.
  5. Phát `SignalR` cập nhật `/QueueBoard` và hiển thị ngay biên nhận STT.
- **Luồng ngoại lệ**:
  - *E1*: Hết khung giờ trống trong ngày hôm nay cho chuyên khoa đó → không tạo bản ghi rác, báo thông điệp hướng dẫn mở thêm ca hoặc đặt ngày mai.
- **Hậu điều kiện**: Khách vãng lai vào thẳng hàng chờ phòng khám mà không phải qua nhiều bước rời rạc.

---

### UC-22: Gọi bệnh nhân vào phòng khám
- **Tác nhân chính**: Bác sĩ (hoặc Quản trị viên).
- **Tiền điều kiện**: Bệnh nhân đã tiếp đón (`CheckedInAtUtc != null`, có `QueueNumber`) và phòng khám hiện không có bệnh nhân nào khác ở trạng thái `InProgress`.
- **Luồng sự kiện chính**:
  1. Tại `/Doctor/Schedule`, bác sĩ bấm **Gọi vào khám** trên thẻ lịch hẹn của bệnh nhân có STT `#XX`.
  2. `QueueUseCase.CallPatientIntoRoomAsync` khóa `queue:{room}:{day}`, kiểm tra `BookingPolicy.CanCallIntoRoom` (xác nhận chưa có ca `InProgress` khác trong phòng).
  3. Chuyển `Status = InProgress`, ghi `StartedAtUtc`, ghi `AuditLog`.
  4. Gửi thông báo trực tiếp tới tài khoản bệnh nhân (*"Mời vào phòng khám — STT #XX"*) và phát `QueueChanged` (`CALLED_IN`) lên `/QueueBoard`.
  5. Màn hình TV `/QueueBoard` chuyển trạng thái phòng sang **ĐANG KHÁM TẠI PHÒNG** và phát âm báo chuông nhẹ (nếu bật chuông).
- **Luồng ngoại lệ**:
  - *E1 (Phòng đang có bệnh nhân khác đang khám)*: Hệ thống từ chối gọi trùng và nhắc bác sĩ hoàn tất ca hiện tại trước.
- **Hậu điều kiện**: Thanh banner *"Đang khám tại phòng"* xuất hiện ở đầu trang bác sĩ và đồng bộ tức thì lên `/QueueBoard`.

---

### UC-23: Hoàn tất ca khám & Ghi Phiếu kết quả khám
- **Tác nhân chính**: Bác sĩ (và Quản trị viên khi cần chỉnh sửa hậu kiểm).
- **Tiền điều kiện**: Lịch hẹn đang ở trạng thái `InProgress` (hoặc đã tiếp đón hợp lệ).
- **Luồng sự kiện chính**:
  1. Bác sĩ bấm **Hoàn tất khám** (hoặc **Hoàn tất & Ghi kết quả** trên banner đầu trang) để mở hộp thoại ghi kết quả.
  2. Bác sĩ nhập **Chẩn đoán / Kết luận khám** (bắt buộc), **Lời dặn & Đơn thuốc tóm tắt** (tùy chọn) và chọn **Ngày đề xuất tái khám** (có nút chọn nhanh `+7 / +14 / +30 ngày`).
  3. `QueueUseCase.CompleteVisitAsync` kiểm tra `BookingPolicy.CanCompleteVisit`, chuyển `Status = Completed`, lưu `CompletedAtUtc`, `Diagnosis`, `DoctorAdvice`, `FollowUpDate` và ghi `AuditLog`.
  4. Tạo thông báo kèm đường dẫn `/Appointments/Summary/{id}` gửi cho bệnh nhân/người giám hộ; phát `QueueChanged` (`COMPLETED`) để gỡ ca đã xong khỏi `/QueueBoard` và đẩy số kế tiếp lên.
- **Luồng thay thế**:
  - *A1 (Chỉnh sửa kết quả sau khi hoàn tất)*: Bác sĩ bấm **Sửa kết quả** (`POST /Doctor/UpdateSummary`) để bổ sung/chỉnh sửa ghi chú mà không làm thay đổi trạng thái hay thời điểm hoàn tất ban đầu.
- **Luồng ngoại lệ**:
  - *E1*: Để trống trường Chẩn đoán hoặc vượt giới hạn ký tự → báo lỗi nhập liệu.
- **Hậu điều kiện**: Khép kín trọn vòng đời lịch hẹn; bệnh nhân mở được `UC-16` ngay lập tức.

---

### UC-28: Quản lý Ca làm việc & Chặn khung giờ nghỉ
- **Tác nhân chính**: Quản trị viên (toàn viện) hoặc Bác sĩ (`UC-24`, chỉ cho ca của chính mình).
- **Tiền điều kiện**: Bác sĩ đang hoạt động.
- **Luồng sự kiện chính**:
  1. Quản trị viên mở `/Admin/Shifts`, chọn thêm ca lẻ hoặc **Tạo ca hàng loạt** theo khoảng ngày & các thứ trong tuần (`T2..CN`), giờ bắt đầu/kết thúc, thời lượng khám (phút) và phòng khám.
  2. `ClinicAdminUseCase.CreateBulkShiftsAsync` kiểm tra `BookingPolicy.IsValidShift` (cùng ngày, thời lượng ≥ 5 phút), tự động bỏ qua ca trùng giờ và tạo toàn bộ ca hợp lệ.
  3. Khi bác sĩ bận đột xuất, có thể tạo **Lịch chặn khung giờ (`DoctorBlockout`)** để ngăn đặt mới trong khoảng đó.
- **Luồng ngoại lệ**:
  - *E1 (Xóa hoặc thu hẹp ca đang có lịch giữ chỗ)*: `BookingPolicy.CanDeleteShift` / `CanUpdateShift` chặn thao tác và báo chính xác số lượng lịch hẹn đang bị ảnh hưởng.
- **Hậu điều kiện**: Các khung giờ mới lập tức khả dụng trên `SlotRanker` (`UC-06`).

---

### UC-30: Thống kê Dashboard thời gian thực & Xuất báo cáo CSV
- **Tác nhân chính**: Quản trị viên (`AdminOnly`).
- **Tiền điều kiện**: Đã đăng nhập vai trò `Admin`.
- **Luồng sự kiện chính**:
  1. Quản trị viên mở `/Admin/Dashboard`, chọn khoảng ngày (`Từ ngày – Đến ngày`) và lọc theo Chuyên khoa (tùy chọn).
  2. `AnalyticsUseCase.GetDashboardAsync` tổng hợp **100% dữ liệu runtime** từ CSDL: Tổng lịch hẹn (chia rõ Hoàn tất / Xác nhận / Đang khám / Chờ duyệt / Hủy / Vắng mặt), Tỷ lệ lấp đầy ca, Điểm hài lòng sau khám, Xu hướng theo ngày, Thống kê theo chuyên khoa, Bản đồ nhiệt giờ cao điểm (`07:00–17:00`) và Hiệu suất tải từng bác sĩ.
  3. Quản trị viên bấm **Xuất Excel (CSV)** (`/Admin/ExportCsv`) để tải bảng báo cáo UTF-8 BOM mở trực tiếp không lỗi font trên Microsoft Excel.
- **Luồng ngoại lệ**:
  - *E1 (Chưa có lịch hẹn ở chế độ dữ liệu sạch)*: Hiển thị KPI `0` chính xác kèm banner hướng dẫn thân thiện (không bịa số liệu ảo).
- **Hậu điều kiện**: Ban quản trị nắm bắt chính xác công suất phòng khám và có tệp báo cáo lưu trữ.
