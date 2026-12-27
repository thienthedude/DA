# Cơ sở dữ liệu CareFlow

CareFlow hỗ trợ **Dual Provider** giữa **SQLite** (mặc định ở môi trường `Development`, tự động tạo bảng và nạp bộ dữ liệu PI 4.2 tại `src/CareFlow.Web/App_Data/careflow.db`) và **SQL Server 2019+ / LocalDB** (lược đồ `careflow`, chuẩn hóa toàn bộ ràng buộc kiểm tra, `ConcurrencyStamp` và bảng kiểm toán `AuditLog`).

Mọi mốc thời gian ca làm việc và lịch khám (`Shift`, `Visit`) đều lưu theo giờ địa phương Việt Nam (**UTC+07:00**); dấu thời gian hệ thống (`CreatedAtUtc`, `UpdatedAtUtc`, `OccurredAtUtc`) lưu chuẩn UTC và quy đổi thống nhất sang **UTC+07:00** khi hiển thị.

## 1. Khởi tạo trên SQL Server 2019+ / LocalDB

Từ thư mục gốc dự án (`medilich`), chạy lần lượt với `sqlcmd` (hoặc mở tệp UTF-8 trong SSMS):

```powershell
sqlcmd -S localhost -E -b -Q "IF DB_ID(N'CareFlowDb') IS NULL CREATE DATABASE CareFlowDb"
sqlcmd -S localhost -E -d CareFlowDb -b -f 65001 -i database/001-careflow-schema.sql
```

Sau đó cấu hình `src/CareFlow.Web/appsettings.Development.json` (hoặc `appsettings.json`):
- Đổi `CareFlow:DatabaseProvider` thành `"SqlServer"`.
- Kiểm tra chuỗi kết nối `ConnectionStrings:SqlServer` (mặc định `Server=(localdb)\MSSQLLocalDB;Database=CareFlowDb;...`).
- Bật `CareFlow:SeedInitialData: true` nếu muốn ứng dụng tự nạp bộ dữ liệu PI 4.2 khi CSDL đang trống.

> **Lưu ý về các tệp lịch sử M0:** Các tệp `001-schema.sql`, `002-demo.sql`, `003-verify.sql` và `004-m1-upgrade.sql` được giữ lại làm dấu vết đối chiếu cho mốc đề cương M0/M1 trước khi hợp nhất sang lược đồ chuẩn **`001-careflow-schema.sql`** (`careflow`).

## 2. Mô hình dữ liệu chuẩn CareFlow (`careflow.*`)

| Bảng | Dữ liệu, ràng buộc & chống xung đột |
|---|---|
| `Specialty`, `Doctor` | Mỗi bác sĩ thuộc một chuyên khoa (`IX_Doctor_Specialty`). Hỗ trợ Optimistic Concurrency (`ConcurrencyStamp`). |
| `Shift` | Mỗi ca thuộc một bác sĩ, bắt đầu và kết thúc trong cùng ngày (`DurationMinutes >= 5`). Khóa phụ duy nhất `(Id, DoctorId)` và chỉ mục `IX_Shift_Doctor_Start`. |
| `Patient`, `Visit` | `Patient` hỗ trợ thêm hồ sơ người thân gia đình (`GuardianUserId`, `Relationship` · `US-15`). Mỗi lịch hẹn `Visit` có mã duy nhất `BookingCode` (`CF-yyyyMMdd-xxxx`), khóa ngoại ghép `(ShiftId, DoctorId)`, `MatchScore`, `CheckedInAtUtc`, `QueueNumber` (số thứ tự phòng khám · `US-13`), `Rating` (1–5 sao) & `RatingComment` (`US-17`), `Reason`, `CancelReason`, `CreatedAtUtc`, `UpdatedAtUtc` và `ConcurrencyStamp`. |
| `AppRole`, `AppUser` | Ba vai trò `Admin`, `Doctor`, `Patient` với `CHECK` ràng buộc chặt khóa ngoại hồ sơ và các chỉ mục duy nhất có điều kiện (`UX_AppUser_DoctorId`, `UX_AppUser_PatientId`, `UX_AppUser_AuthSubject`). |
| `AuditLog` | Lưu vết thời gian thực mọi thao tác đặt/xác nhận/tiếp đón/đổi/hủy lịch, ca làm việc, lịch nghỉ, hàng chờ, danh mục và tài khoản (`IX_AuditLog_OccurredAt`). |
| `Notification` | Trung tâm thông báo thời gian thực theo từng `AppUser` (đồng bộ qua SignalR group `user:{id}`, hỗ trợ đánh dấu đã đọc · `US-11`). |
| `WaitlistEntry` | Hàng chờ thông minh của bệnh nhân theo chuyên khoa/bác sĩ/ngày/buổi — tự động báo khi có lịch hủy (`US-07`). |
| `DoctorBlockout` | Khung giờ nghỉ phép / họp chuyên môn của bác sĩ, chặn tạo nếu trùng lịch hẹn đang giữ chỗ (`BR-05`, `US-10`). |
| `OutboxMessage` | Lịch sử thông báo nhắc lịch tự động (Email/SMS mô phỏng) với ràng buộc duy nhất `(VisitId, ReminderType)` đảm bảo chạy nền idempotent (`US-14`). |
| `SeedHistory` | Đánh dấu phiên bản bộ nạp mẫu để đảm bảo chạy lại an toàn (idempotent). |

## 3. Bộ dữ liệu chuẩn PI 4.2 (Development Auto-Seed)

| Tài khoản (`CareFlow@123`) | Chuyên khoa | Bác sĩ | Bệnh nhân | Ca làm | Lịch hẹn |
|---:|---:|---:|---:|---:|---:|
| 61 (1 Admin `admin`, 10 Doctor `doctor01..10`, 50 Patient `patient01..50`) | 5 | 10 | 50 | 90+ | 126 (phân bổ 9 ngày quanh ngày hiện tại) |

## 4. Quy trình truy vấn khoảng bận & khóa chống xung đột (`BR-02`, `BR-05`)

Truy vấn khoảng bận áp dụng nửa mở (`[Start, End)`), cho phép hai lịch khám tiếp giáp nhau hợp lệ:

```sql
SELECT v.DoctorId, v.[Start], v.[End], v.Status
FROM careflow.Visit AS v
WHERE v.DoctorId = @DoctorId
  AND v.Status IN ('Pending', 'Confirmed')
  AND v.[Start] < @CandidateEnd
  AND v.[End] > @CandidateStart;
```

Mọi thao tác thay đổi khả dụng (`CreateBookingAsync`, `RescheduleBookingAsync`, `UpdateShiftAsync`, `DeleteShiftAsync`) đều thực hiện đồng thời 3 lớp bảo vệ:
1. **Khóa tuần tự theo tài nguyên (`KeyedAsyncLock`)** theo thứ tự mã tăng dần (`doctor:{id}`, `patient:{id}`) tránh deadlock nội bộ.
2. **Giao dịch `Serializable` + khóa cập nhật hàng bác sĩ (`WITH (UPDLOCK, HOLDLOCK)`)** trên SQL Server để kiểm tra lại khoảng trùng cho cả bác sĩ lẫn bệnh nhân trước khi ghi.
3. **Optimistic Concurrency (`ConcurrencyStamp`)** chống ghi đè khi hai phiên cùng chỉnh sửa hoặc đổi/hủy cùng một bản ghi (trả mã `ConcurrencyConflict` / HTTP `409 Conflict`).
