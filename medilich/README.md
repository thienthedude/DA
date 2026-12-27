# CareFlow — Hệ thống Quản lý Bệnh nhân & Đặt lịch khám Thông minh

Nền tảng **ASP.NET Core (.NET 10)** kiến trúc 4 tầng chặt chẽ (**Domain → Application → Infrastructure → Web MVC + REST API v1 + SignalR Real-Time**), thực hiện theo Đề cương Đồ án Tốt nghiệp H01 (*Development of a Medical Appointment and Patient Management System with Intelligent Scheduling*), chạy mượt trên cả **Visual Studio Community (2022/2026)** lẫn **Visual Studio Code**.

## Kiến trúc 4 tầng chặt chẽ & Chống xung đột

| Tầng / Project | Trách nhiệm & Ràng buộc phụ thuộc |
|---|---|
| `src/CareFlow.Domain` | Miền nghiệp vụ thuần C#: `SlotRanker` (4 chiến lược `SchedulingMode` + Fallback 7 ngày), `BookingPolicy` (`BR-01`..`BR-05`, UTC+7), `TicketQrParser`, và `QueueEngine`. **0 phụ thuộc ngoài.** |
| `src/CareFlow.Application` | Toàn bộ Use-Case Interfaces (`IScheduleUseCase`, `IBookingUseCase`, `IAuthUseCase`, `IClinicAdminUseCase`, `IAnalyticsUseCase`, `IAuditLogUseCase`, `IQueueUseCase`, `IOutboxUseCase`, `IFamilyUseCase`, `IFeedbackUseCase`, `ISystemToolsUseCase`), DTOs bất biến, `AppErrorCode`, và cổng `IRealtimeNotifier`. **Chỉ phụ thuộc Domain (0 EF Core, 0 MVC).** |
| `src/CareFlow.Infrastructure` | `CareFlowDbContext` (Dual Provider SQL Server schema `careflow` / SQLite auto-seed), khóa giao dịch `BR-05` (`UPDLOCK/HOLDLOCK` + `KeyedAsyncLock`), **Optimistic Concurrency (`ConcurrencyStamp`)**, `LoginAttemptGuard` (chống Brute-Force), `ReminderBackgroundService` (nhắc lịch 24h/2h + Outbox), bảng **`AuditLog`**, và bộ nạp dữ liệu PI 4.2. |
| `src/CareFlow.Web` | Giao diện ASP.NET Core MVC (Modern Clinical SaaS + Light/Dark mode + Animation), **REST API v1 (`/api/v1/*`)**, đặc tả **OpenAPI 3.0.3 (`/openapi/v1.json`)**, **API Explorer (`/api/docs`, `/swagger`)**, và **SignalR Hub (`/hubs/schedule`)**. **Tuyệt đối không tiêm `DbContext` vào bất kỳ Controller nào** (được khóa bằng `ArchitectureGuardrailTests`). |
| `tests/CareFlow.Checks` | Bộ kiểm thử hợp đồng Domain nhanh (10/10). |
| `tests/CareFlow.Tests` | Bộ kiểm thử xUnit: Architecture Guardrails, Domain, PI 4.2 Seeder, tranh chấp đặt trùng song song `BR-05`, xung đột `ConcurrencyStamp`, REST API / OpenAPI / SignalR Negotiate và phân quyền RBAC 3 vai trò. |

## Điểm nổi bật về Dữ liệu thực, Thời gian thực & CareFlow v2–v3 (`US-01` → `US-18`)
- **Bố cục khoa học 3 bước & 4 Chiến lược xếp hạng (`US-01`, `US-02`, `US-16`)**: Trang chủ gọn nhẹ với thanh chọn nhanh 5 chuyên khoa, lọc buổi (Sáng/Chiều), **4 chiến lược trọng số** (`Cân bằng`, `Sát giờ nhất`, `Bác sĩ ít chờ`, `Khám sớm nhất`), **thanh phân rã 3 thành phần điểm** trực quan trên từng thẻ khung giờ và Workspace Sidebar đồng bộ cho cả 3 vai trò.
- **Hành trình Bệnh nhân & Gia đình đầy đủ (`US-04`..`US-07`, `US-15`, `US-17`)**: Nhớ đúng khung giờ đã chọn xuyên qua Đăng nhập, **Quản lý Hồ sơ người thân (`/Account/Family`)** để đặt hộ và theo dõi chung, **Phiếu hẹn khám Điện tử** có **mã QR SVG sinh offline** + in A5/A4 + tải **`.ics`**, trang **Đội ngũ bác sĩ (`/Doctors`)**, **Tra cứu bảo mật (`/Lookup`)**, **Hàng chờ thông minh (`/Appointments/Waitlist`)**, và **Đánh giá trải nghiệm đón tiếp 1–5 sao**.
- **Vận hành Quầy tiếp đón, Tự động hóa & Quản trị (`US-03`, `US-08`..`US-14`, `US-16`, `US-17`)**: **Quầy Check-in QR (`/Staff/CheckIn`)** cấp số thứ tự tuần tự + **Màn hình TV phòng chờ Real-Time (`/QueueBoard`)**, **Background Worker nhắc lịch 24h/2h + Hộp thư Outbox (`/Admin/Outbox`)**, **Bản đồ nhiệt giờ cao điểm SVG**, **Chống Brute-Force đăng nhập**, **Sao lưu SQLite & Khôi phục dữ liệu mẫu (`/Admin/SystemTools`)**, **Tìm kiếm `Ctrl+K`**, **Chuông Thông báo SignalR**, **Timeline Bác sĩ + Tái khám nhanh (+7/+14/+30 ngày)**, **Lịch nghỉ (`DoctorBlockout`)**, và **Hồ sơ Bệnh nhân 360°**.
- **Thời gian rõ ràng chuẩn UTC+7 & Dữ liệu PI 4.2**: 61 tài khoản, 5 chuyên khoa, 10 bác sĩ, 50 bệnh nhân, 90+ ca và 126 lịch hẹn phân bổ đều 9 ngày. Xem chi tiết 18 User Stories tại [docs/USER-STORIES.md](docs/USER-STORIES.md).

## Chạy nhanh (Visual Studio Community & VS Code)

```powershell
dotnet build CareFlow.slnx -m:1
dotnet run --no-build --project tests/CareFlow.Checks
dotnet test --no-build tests/CareFlow.Tests/CareFlow.Tests.csproj
dotnet run --no-build --project src/CareFlow.Web --launch-profile http
```

- Truy cập Website: **http://localhost:5080**
- Truy cập Bảng gọi số phòng chờ (TV): **http://localhost:5080/QueueBoard**
- Truy cập REST API Explorer: **http://localhost:5080/api/docs** (hoặc `/swagger`)
- Tải OpenAPI 3.0.3 JSON: **http://localhost:5080/openapi/v1.json**
- **Khởi chạy bằng Docker Compose (`US-18`)**: `docker compose up --build` (SQLite trên cổng `5080`) hoặc `docker compose --profile sqlserver up --build` (SQL Server 2022 + Web trên cổng `5081`).
- **Khởi chạy 1 chạm bằng Windows `.bat`**: nhấp đúp **`CareFlow.bat`** (ở thư mục gốc) hoặc **`medilich/careflow-launcher.bat`** để chọn chạy **Windows Web (`run-windows.bat`)**, mở trên **Android Emulator dạng Mobile PWA (`run-android-emu.bat`)**, build hoặc chạy test.
- **Visual Studio Community**: mở `CareFlow.sln` (hoặc `CareFlow.slnx`), đặt `CareFlow.Web` làm Startup Project → nhấn **F5**.
- **VS Code**: mở thư mục `medilich` (hoặc thư mục cha) → nhấn **F5**.

### Tài khoản mẫu (Mật khẩu chung: `CareFlow@123`)
| Vai trò | Tên đăng nhập |
|---|---|
| Quản trị viên | `admin` |
| Bác sĩ (10 tài khoản) | `doctor01` … `doctor10` |
| Bệnh nhân (50 tài khoản) | `patient01` … `patient50` |

Xem thêm hướng dẫn chuyển sang SQL Server (`database/001-careflow-schema.sql`) và cấu hình IDE tại [docs/HUONG-DAN-CHAY-VS-VSCODE.md](docs/HUONG-DAN-CHAY-VS-VSCODE.md).
