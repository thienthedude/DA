using System.Globalization;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Web.Models;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

public sealed class AdminController(
    IAnalyticsUseCase analyticsUseCase,
    IBookingUseCase bookingUseCase,
    IClinicAdminUseCase clinicAdminUseCase,
    IAuditLogUseCase auditLogUseCase,
    IBlockoutUseCase blockoutUseCase,
    IOutboxUseCase outboxUseCase,
    ISystemToolsUseCase systemToolsUseCase,
    IQueueUseCase queueUseCase,
    TimeProvider clock) : Controller
{
    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/Dashboard")]
    [HttpGet("/Admin")]
    public async Task<IActionResult> Dashboard(string? from = null, string? to = null, int? specialtyId = null, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var inv = CultureInfo.InvariantCulture;
        var fromDay = DateOnly.TryParseExact(from, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pf) ? pf : today.AddDays(-2);
        var toDay = DateOnly.TryParseExact(to, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pt) ? pt : today.AddDays(6);

        var analytics = await analyticsUseCase.GetDashboardAsync(fromDay, toDay, specialtyId, ct);
        var specialties = await clinicAdminUseCase.GetSpecialtiesAsync(ct);

        return View(new AdminDashboardViewModel { Analytics = analytics, Specialties = specialties, SelectedSpecialtyId = specialtyId });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/ExportCsv")]
    public async Task<IActionResult> ExportCsv(string? from, string? to, int? specialtyId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var inv = CultureInfo.InvariantCulture;
        var fromDay = DateOnly.TryParseExact(from, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pf) ? pf : today.AddDays(-2);
        var toDay = DateOnly.TryParseExact(to, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pt) ? pt : today.AddDays(6);

        var bytes = await analyticsUseCase.ExportVisitsCsvAsync(fromDay, toDay, specialtyId, ct);
        return File(bytes, "text/csv; charset=utf-8", $"careflow-thong-ke-{fromDay:yyyyMMdd}-{toDay:yyyyMMdd}.csv");
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpGet("/Admin/Appointments")]
    public async Task<IActionResult> Appointments(
        string? q = null, int? specialtyId = null, int? doctorId = null,
        string status = "all", string? from = null, string? to = null,
        string sortBy = "start_desc", int page = 1, int pageSize = 15, CancellationToken ct = default)
    {
        var now = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var today = DateOnly.FromDateTime(now);
        var inv = CultureInfo.InvariantCulture;
        var fromDay = DateOnly.TryParseExact(from, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pf) ? pf : today.AddDays(-2);
        var toDay = DateOnly.TryParseExact(to, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pt) ? pt : today.AddDays(7);

        var allVisits = await bookingUseCase.GetAdminAppointmentsAsync(
            new AppointmentFilterQuery(fromDay, toDay, q, specialtyId, doctorId, status, sortBy), ct);
        var (paged, pagination) = Paginate(allVisits, page, pageSize, nameof(Appointments), new Dictionary<string, string?>
        {
            ["q"] = q,
            ["specialtyId"] = specialtyId?.ToString(inv),
            ["doctorId"] = doctorId?.ToString(inv),
            ["status"] = status,
            ["from"] = fromDay.ToString("yyyy-MM-dd", inv),
            ["to"] = toDay.ToString("yyyy-MM-dd", inv),
            ["sortBy"] = sortBy
        });

        var specialties = await clinicAdminUseCase.GetSpecialtiesAsync(ct);
        var doctors = await clinicAdminUseCase.GetDoctorsAsync(null, ct);

        return View(new AdminAppointmentsViewModel
        {
            Query = q ?? "", SpecialtyId = specialtyId, DoctorId = doctorId, Status = status, SortBy = sortBy,
            FromDay = fromDay, ToDay = toDay, NowVietnam = now,
            Specialties = specialties, Doctors = doctors, Visits = paged, Pagination = pagination
        });
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpPost("/Admin/ConfirmVisit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmVisit(int visitId, string? concurrencyStamp, string? returnUrl, CancellationToken ct)
    {
        var res = await bookingUseCase.ConfirmBookingAsync(User.ToActorContext()!, visitId, concurrencyStamp, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã xác nhận lịch hẹn." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Appointments));
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpPost("/Admin/CheckInVisit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckInVisit(int visitId, string? returnUrl, CancellationToken ct)
    {
        var res = await bookingUseCase.CheckInVisitAsync(User.ToActorContext()!, visitId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã đánh dấu tiếp đón bệnh nhân." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Appointments));
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpPost("/Admin/CancelVisit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelVisit(int visitId, string? cancelReason, string? concurrencyStamp, string? returnUrl, CancellationToken ct)
    {
        var res = await bookingUseCase.CancelBookingAsync(User.ToActorContext()!, visitId, cancelReason, concurrencyStamp, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã hủy lịch hẹn." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Appointments));
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpPost("/Admin/MarkNoShow")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkNoShow(int visitId, string? note, string? returnUrl, CancellationToken ct)
    {
        var res = await queueUseCase.MarkNoShowAsync(User.ToActorContext()!, visitId, note, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã ghi nhận bệnh nhân vắng mặt."
            : (res.ErrorMessage ?? "Không thể ghi nhận bệnh nhân vắng mặt.");
        return BackOr(returnUrl, nameof(Appointments));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/Specialties")]
    public async Task<IActionResult> Specialties(CancellationToken ct) =>
        View(await clinicAdminUseCase.GetSpecialtiesAsync(ct));

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/CreateSpecialty")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateSpecialty(string name, string code, string description, string iconKey, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.CreateSpecialtyAsync(User.ToActorContext()!, new(name, code, description, iconKey), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã thêm chuyên khoa." : res.ErrorMessage;
        return RedirectToAction(nameof(Specialties));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/UpdateSpecialty")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSpecialty(int id, string name, string code, string description, string iconKey, string? concurrencyStamp, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.UpdateSpecialtyAsync(User.ToActorContext()!, id, new(name, code, description, iconKey, concurrencyStamp), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã cập nhật chuyên khoa." : res.ErrorMessage;
        return RedirectToAction(nameof(Specialties));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/DeleteSpecialty")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteSpecialty(int id, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.DeleteSpecialtyAsync(User.ToActorContext()!, id, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã xóa chuyên khoa." : res.ErrorMessage;
        return RedirectToAction(nameof(Specialties));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/Doctors")]
    public async Task<IActionResult> Doctors(int? specialtyId = null, CancellationToken ct = default) =>
        View(new AdminDoctorsViewModel
        {
            SpecialtyId = specialtyId,
            Specialties = await clinicAdminUseCase.GetSpecialtiesAsync(ct),
            Doctors = await clinicAdminUseCase.GetDoctorsAsync(specialtyId, ct)
        });

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/CreateDoctor")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateDoctor(int specialtyId, string name, string title, int yearsExperience, string clinicRoom, string bio, string? newUserName, string? newPassword, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.CreateDoctorAsync(User.ToActorContext()!, new(specialtyId, name, title, yearsExperience, clinicRoom, bio, true, newUserName, newPassword), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã thêm bác sĩ mới." : res.ErrorMessage;
        return RedirectToAction(nameof(Doctors));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/UpdateDoctor")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateDoctor(int id, int specialtyId, string name, string title, int yearsExperience, string clinicRoom, string bio, bool isActive, string? concurrencyStamp, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.UpdateDoctorAsync(User.ToActorContext()!, id, new(specialtyId, name, title, yearsExperience, clinicRoom, bio, isActive, null, null, concurrencyStamp), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã cập nhật bác sĩ." : res.ErrorMessage;
        return RedirectToAction(nameof(Doctors));
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpGet("/Admin/Patients")]
    public async Task<IActionResult> Patients(string? q = null, int page = 1, int pageSize = 15, CancellationToken ct = default)
    {
        var all = await clinicAdminUseCase.GetPatientsAsync(q, 500, ct);
        var (paged, pagination) = Paginate(all, page, pageSize, nameof(Patients), new Dictionary<string, string?> { ["q"] = q });
        return View(new AdminPatientsViewModel { Query = q ?? "", Patients = paged, Pagination = pagination });
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpPost("/Admin/CreatePatient")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePatient(string name, DateOnly? dateOfBirth, string gender, string phone, string email, string address, string notes, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.CreatePatientAsync(User.ToActorContext()!, new(name, dateOfBirth, gender, phone, email, address, notes), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã thêm hồ sơ bệnh nhân." : res.ErrorMessage;
        return RedirectToAction(nameof(Patients));
    }

    [Authorize(Policy = "FrontDeskOrAdmin")]
    [HttpPost("/Admin/UpdatePatient")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdatePatient(int id, string name, DateOnly? dateOfBirth, string gender, string phone, string email, string address, string notes, string? concurrencyStamp, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.UpdatePatientAsync(User.ToActorContext()!, id, new(name, dateOfBirth, gender, phone, email, address, notes, concurrencyStamp), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã cập nhật hồ sơ bệnh nhân." : res.ErrorMessage;
        return RedirectToAction(nameof(Patients));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/Shifts")]
    public async Task<IActionResult> Shifts(int? doctorId = null, string? from = null, int page = 1, int pageSize = 15, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var inv = CultureInfo.InvariantCulture;
        var fromDay = DateOnly.TryParseExact(from, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pf) ? pf : today;
        var allShifts = await clinicAdminUseCase.GetShiftsAsync(doctorId, fromDay, 300, ct);
        var (paged, pagination) = Paginate(allShifts, page, pageSize, nameof(Shifts), new Dictionary<string, string?>
        {
            ["doctorId"] = doctorId?.ToString(inv),
            ["from"] = fromDay.ToString("yyyy-MM-dd", inv)
        });

        return View(new AdminShiftsViewModel
        {
            DoctorId = doctorId, FromDay = fromDay, Today = today,
            Doctors = await clinicAdminUseCase.GetDoctorsAsync(null, ct),
            Shifts = paged,
            Blockouts = await blockoutUseCase.GetBlockoutsAsync(doctorId, fromDay, ct),
            Pagination = pagination
        });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/CreateShift")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateShift(int doctorId, DateOnly day, TimeOnly startTime, TimeOnly endTime, int durationMinutes, string? clinicRoom, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.CreateShiftAsync(User.ToActorContext()!, new(doctorId, day, startTime, endTime, durationMinutes, clinicRoom ?? ""), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã thêm ca làm việc." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts), new { doctorId });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/CreateBulkShifts")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateBulkShifts(int doctorId, DateOnly fromDay, DateOnly toDay, int[] daysOfWeek, TimeOnly startTime, TimeOnly endTime, int durationMinutes, string? clinicRoom, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.CreateBulkShiftsAsync(User.ToActorContext()!, new(doctorId, fromDay, toDay, daysOfWeek ?? [], startTime, endTime, durationMinutes, clinicRoom ?? ""), ct);
        if (res.Success && res.Value is not null)
            TempData["ToastSuccess"] = $"Đã tạo {res.Value.CreatedCount} ca mới (bỏ qua {res.Value.SkippedOverlapCount} ca trùng).";
        else TempData["ToastError"] = res.ErrorMessage;
        return RedirectToAction(nameof(Shifts), new { doctorId });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/UpdateShift")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateShift(int shiftId, int doctorId, DateOnly day, TimeOnly startTime, TimeOnly endTime, int durationMinutes, string? clinicRoom, string? concurrencyStamp, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.UpdateShiftAsync(User.ToActorContext()!, shiftId, new(doctorId, day, startTime, endTime, durationMinutes, clinicRoom ?? "", concurrencyStamp), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã cập nhật ca làm việc." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/DeleteShift")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteShift(int shiftId, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.DeleteShiftAsync(User.ToActorContext()!, shiftId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã xóa ca làm việc." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/CreateBlockout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateBlockout(int doctorId, DateOnly day, TimeOnly startTime, TimeOnly endTime, string? reason, CancellationToken ct)
    {
        var res = await blockoutUseCase.CreateBlockoutAsync(User.ToActorContext()!, new(doctorId, day, startTime, endTime, reason ?? ""), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã thêm lịch chặn giờ / nghỉ phép bác sĩ." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts), new { doctorId });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/DeleteBlockout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteBlockout(int blockoutId, CancellationToken ct)
    {
        var res = await blockoutUseCase.DeleteBlockoutAsync(User.ToActorContext()!, blockoutId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã gỡ bỏ lịch chặn giờ." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/Users")]
    public async Task<IActionResult> Users(string role = "all", string? q = null, int page = 1, int pageSize = 15, CancellationToken ct = default)
    {
        var all = await clinicAdminUseCase.GetUsersAsync(role, q, ct);
        var (paged, pagination) = Paginate(all, page, pageSize, nameof(Users), new Dictionary<string, string?> { ["role"] = role, ["q"] = q });
        return View(new AdminUsersViewModel
        {
            RoleFilter = role, Query = q ?? "",
            CurrentUserId = User.ToActorContext()?.UserId ?? 0,
            Users = paged, Pagination = pagination
        });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/ToggleUserEnabled")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleUserEnabled(int userId, string? returnUrl, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.ToggleUserEnabledAsync(User.ToActorContext()!, userId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã cập nhật trạng thái tài khoản." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Users));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/ResetUserPassword")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetUserPassword(int userId, string newPassword, string? returnUrl, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.ResetUserPasswordAsync(User.ToActorContext()!, userId, newPassword, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã đặt lại mật khẩu." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Users));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/AuditLogs")]
    public async Task<IActionResult> AuditLogs(string entityType = "all", string? q = null, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        var all = await auditLogUseCase.GetRecentLogsAsync(250, entityType, q, ct);
        var (paged, pagination) = Paginate(all, page, pageSize, nameof(AuditLogs), new Dictionary<string, string?> { ["entityType"] = entityType, ["q"] = q });
        return View(new AdminAuditLogsViewModel
        {
            EntityType = entityType, Query = q ?? "",
            GeneratedAtVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow()),
            Logs = paged, Pagination = pagination
        });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/Outbox")]
    public async Task<IActionResult> Outbox(string channel = "all", CancellationToken ct = default)
    {
        var messages = await outboxUseCase.GetMessagesAsync(channel, 150, ct);
        return View(new AdminOutboxViewModel
        {
            ChannelFilter = channel,
            GeneratedAtVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow()),
            Messages = messages
        });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/RunReminders")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RunReminders(CancellationToken ct = default)
    {
        var result = await outboxUseCase.RunDueRemindersAsync(ct);
        TempData[result.TotalSent > 0 ? "ToastSuccess" : "ToastInfo"] = result.TotalSent > 0
            ? $"Đã gửi {result.TotalSent} nhắc lịch khám cho bệnh nhân ({result.RemindersSent24h} lịch trước 24 giờ, {result.RemindersSent2h} lịch trước 2 giờ)."
            : "Chưa có lịch hẹn mới nào đến thời điểm gửi nhắc khám.";
        return RedirectToAction(nameof(Outbox));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/SystemTools")]
    public async Task<IActionResult> SystemTools(CancellationToken ct = default)
    {
        var status = await systemToolsUseCase.GetStatusAsync(ct);
        return View(new AdminSystemToolsViewModel
        {
            Status = status,
            NowVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow())
        });
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpGet("/Admin/DownloadBackup")]
    public async Task<IActionResult> DownloadBackup(CancellationToken ct = default)
    {
        var res = await systemToolsUseCase.CreateSqliteBackupAsync(User.ToActorContext()!, ct);
        if (!res.Success)
        {
            TempData["ToastError"] = res.ErrorMessage;
            return RedirectToAction(nameof(SystemTools));
        }
        return File(res.Value.Bytes, "application/octet-stream", res.Value.FileName);
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/ResetDemoData")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetDemoData(CancellationToken ct = default)
    {
        var res = await systemToolsUseCase.ResetDemoDataAsync(User.ToActorContext()!, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã nạp bộ dữ liệu minh họa thành công."
            : res.ErrorMessage;
        return RedirectToAction(nameof(SystemTools));
    }

    [Authorize(Policy = "AdminOnly")]
    [HttpPost("/Admin/ClearOperationalData")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ClearOperationalData(CancellationToken ct = default)
    {
        var res = await systemToolsUseCase.ClearOperationalDataAsync(User.ToActorContext()!, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã đưa hệ thống về trạng thái dữ liệu sạch (0 lịch hẹn mẫu)."
            : res.ErrorMessage;
        return RedirectToAction(nameof(SystemTools));
    }

    private static (IReadOnlyList<T> Items, PaginationModel Pagination) Paginate<T>(
        IReadOnlyList<T> all, int page, int pageSize, string action, Dictionary<string, string?> queryParams)
    {
        int safeSize = Math.Clamp(pageSize, 10, 50);
        int totalPages = Math.Max(1, (int)Math.Ceiling((double)all.Count / safeSize));
        int safePage = Math.Clamp(page, 1, totalPages);
        var items = all.Skip((safePage - 1) * safeSize).Take(safeSize).ToArray();
        return (items, new PaginationModel
        {
            Page = safePage,
            PageSize = safeSize,
            TotalCount = all.Count,
            Action = action,
            Controller = "Admin",
            QueryParams = queryParams
        });
    }

    private IActionResult BackOr(string? returnUrl, string action) =>
        !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(action);
}
