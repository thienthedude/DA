using System.Globalization;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Web.Models;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

public sealed class DoctorController(
    IBookingUseCase bookingUseCase,
    IClinicAdminUseCase clinicAdminUseCase,
    IBlockoutUseCase blockoutUseCase,
    IQueueUseCase queueUseCase,
    TimeProvider clock) : Controller
{
    [Authorize(Policy = "DoctorOnly")]
    [HttpGet("/Doctor/Schedule")]
    public async Task<IActionResult> Schedule(string? from = null, string? to = null, string status = "all", CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor?.DoctorId is null) return RedirectToAction("AccessDenied", "Account");

        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var inv = CultureInfo.InvariantCulture;
        var fromDay = DateOnly.TryParseExact(from, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pf) ? pf : today;
        var toDay = DateOnly.TryParseExact(to, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pt) ? pt : today.AddDays(6);

        var res = await bookingUseCase.GetDoctorScheduleAsync(actor, fromDay, toDay, status, ct);
        if (!res.Success || res.Value is null) return RedirectToAction("AccessDenied", "Account");

        ViewData["StatusFilter"] = status;
        return View(res.Value);
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/ConfirmVisit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmVisit(int visitId, string? concurrencyStamp, string? returnUrl, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await bookingUseCase.ConfirmBookingAsync(actor, visitId, concurrencyStamp, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã xác nhận lịch khám thành công." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Schedule));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/BatchConfirmDay")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> BatchConfirmDay(DateOnly day, string? returnUrl, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await bookingUseCase.BatchConfirmDoctorVisitsAsync(actor, day, ct);
        if (res.Success && res.Value is not null)
        {
            TempData["ToastSuccess"] = res.Value.ConfirmedCount > 0
                ? $"Đã xác nhận nhanh {res.Value.ConfirmedCount} lịch chờ trong ngày {day:dd/MM/yyyy}."
                : $"Không còn lịch chờ hợp lệ nào trong ngày {day:dd/MM/yyyy}.";
        }
        else TempData["ToastError"] = res.ErrorMessage;
        return BackOr(returnUrl, nameof(Schedule));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/CheckInVisit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CheckInVisit(int visitId, string? returnUrl, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await bookingUseCase.CheckInVisitAsync(actor, visitId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã đánh dấu tiếp đón bệnh nhân." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Schedule));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/CancelVisit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelVisit(int visitId, string? cancelReason, string? concurrencyStamp, string? returnUrl, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await bookingUseCase.CancelBookingAsync(actor, visitId, cancelReason, concurrencyStamp, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã hủy lịch khám và giải phóng khung giờ." : res.ErrorMessage;
        return BackOr(returnUrl, nameof(Schedule));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/CallIntoRoom")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CallIntoRoom(int visitId, string? returnUrl, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await queueUseCase.CallPatientIntoRoomAsync(actor, visitId, ct);
        if (res.Success && res.Value is not null)
            TempData["ToastSuccess"] = $"Đã gọi số #{(res.Value.QueueNumber ?? 0):00} — BN {res.Value.PatientName} vào phòng khám.";
        else
            TempData["ToastError"] = res.ErrorMessage ?? "Không thể gọi bệnh nhân vào phòng khám.";
        return BackOr(returnUrl, nameof(Schedule));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/CompleteVisit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteVisit(
        int visitId,
        string diagnosis,
        string? doctorAdvice,
        DateOnly? followUpDate,
        string? returnUrl,
        CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await queueUseCase.CompleteVisitAsync(
            actor,
            new CompleteVisitCommand(visitId, diagnosis ?? "", doctorAdvice, followUpDate),
            ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã hoàn tất ca khám và gửi phiếu kết quả cho bệnh nhân."
            : (res.ErrorMessage ?? "Không thể hoàn tất ca khám.");
        return BackOr(returnUrl, nameof(Schedule));
    }

    [Authorize(Roles = "Doctor,Admin")]
    [HttpPost("/Doctor/UpdateSummary")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSummary(
        int visitId,
        string diagnosis,
        string? doctorAdvice,
        DateOnly? followUpDate,
        string? returnUrl,
        CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await queueUseCase.UpdateClinicalSummaryAsync(
            actor,
            new CompleteVisitCommand(visitId, diagnosis ?? "", doctorAdvice, followUpDate),
            ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã cập nhật phiếu kết quả khám thành công."
            : (res.ErrorMessage ?? "Không thể cập nhật phiếu kết quả khám.");

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);
        return actor.Role == UserRole.Admin
            ? RedirectToAction("Summary", "Appointments", new { id = visitId })
            : RedirectToAction(nameof(Schedule));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/MarkNoShow")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkNoShow(int visitId, string? note, string? returnUrl, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await queueUseCase.MarkNoShowAsync(actor, visitId, note, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? "Đã ghi nhận bệnh nhân vắng mặt."
            : (res.ErrorMessage ?? "Không thể ghi nhận bệnh nhân vắng mặt.");
        return BackOr(returnUrl, nameof(Schedule));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpGet("/Doctor/Shifts")]
    public async Task<IActionResult> Shifts(CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor?.DoctorId is null) return RedirectToAction("AccessDenied", "Account");

        var doctors = await clinicAdminUseCase.GetDoctorsAsync(null, ct);
        var doctor = doctors.FirstOrDefault(d => d.Id == actor.DoctorId.Value);
        if (doctor is null) return RedirectToAction("AccessDenied", "Account");

        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var shifts = await clinicAdminUseCase.GetShiftsAsync(doctor.Id, today.AddDays(-2), 150, ct);
        var blockouts = await blockoutUseCase.GetBlockoutsAsync(doctor.Id, today.AddDays(-1), ct);

        return View(new DoctorShiftsViewModel { Doctor = doctor, Today = today, Shifts = shifts, Blockouts = blockouts });
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/CreateShift")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateShift(DateOnly day, TimeOnly startTime, TimeOnly endTime, int durationMinutes, string? clinicRoom, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await clinicAdminUseCase.CreateShiftAsync(actor,
            new SaveShiftCommand(actor.DoctorId!.Value, day, startTime, endTime, durationMinutes, clinicRoom ?? ""), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã thêm ca làm việc mới." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/CreateBulkShifts")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateBulkShifts(DateOnly fromDay, DateOnly toDay, int[] daysOfWeek, TimeOnly startTime, TimeOnly endTime, int durationMinutes, string? clinicRoom, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await clinicAdminUseCase.CreateBulkShiftsAsync(actor,
            new BulkShiftCommand(actor.DoctorId!.Value, fromDay, toDay, daysOfWeek ?? [], startTime, endTime, durationMinutes, clinicRoom ?? ""), ct);
        if (res.Success && res.Value is not null)
            TempData["ToastSuccess"] = $"Đã tạo {res.Value.CreatedCount} ca mới (bỏ qua {res.Value.SkippedOverlapCount} ca trùng).";
        else
            TempData["ToastError"] = res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/UpdateShift")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateShift(int shiftId, DateOnly day, TimeOnly startTime, TimeOnly endTime, int durationMinutes, string? clinicRoom, string? concurrencyStamp, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await clinicAdminUseCase.UpdateShiftAsync(actor, shiftId,
            new SaveShiftCommand(actor.DoctorId!.Value, day, startTime, endTime, durationMinutes, clinicRoom ?? "", concurrencyStamp), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã cập nhật ca làm việc." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/DeleteShift")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteShift(int shiftId, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await clinicAdminUseCase.DeleteShiftAsync(actor, shiftId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã xóa ca làm việc." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/CreateBlockout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateBlockout(DateOnly day, TimeOnly startTime, TimeOnly endTime, string? reason, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await blockoutUseCase.CreateBlockoutAsync(actor,
            new CreateBlockoutCommand(actor.DoctorId!.Value, day, startTime, endTime, reason ?? ""), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã đăng ký lịch nghỉ / chặn khung giờ thành công." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    [Authorize(Policy = "DoctorOnly")]
    [HttpPost("/Doctor/DeleteBlockout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteBlockout(int blockoutId, CancellationToken ct)
    {
        var actor = User.ToActorContext()!;
        var res = await blockoutUseCase.DeleteBlockoutAsync(actor, blockoutId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã gỡ bỏ lịch chặn giờ." : res.ErrorMessage;
        return RedirectToAction(nameof(Shifts));
    }

    private IActionResult BackOr(string? returnUrl, string action) =>
        !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(action);
}
