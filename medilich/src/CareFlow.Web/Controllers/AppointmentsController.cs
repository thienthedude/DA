using System.Globalization;
using System.Text;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Web.Models;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

[Authorize]
public sealed class AppointmentsController(
    IBookingUseCase bookingUseCase,
    IScheduleUseCase scheduleUseCase,
    IWaitlistUseCase waitlistUseCase,
    IFeedbackUseCase feedbackUseCase,
    TimeProvider clock) : Controller
{
    [HttpGet("/Appointments")]
    public async Task<IActionResult> Index(string tab = "upcoming", CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");
        if (actor.Role is UserRole.Admin or UserRole.Receptionist) return RedirectToAction("Appointments", "Admin");
        if (actor.Role == UserRole.Doctor) return RedirectToAction("Schedule", "Doctor");

        var now = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var all = await bookingUseCase.GetPatientVisitsAsync(actor, ct);
        var waitlist = await waitlistUseCase.GetMineAsync(actor, ct);
        var upcoming = all
            .Where(v => v.Status == VisitStatus.InProgress
                || ((v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed) && v.Start >= now))
            .OrderBy(v => v.Start)
            .ToList();
        var cancelled = all.Where(v => v.Status == VisitStatus.Cancelled).ToList();

        var filtered = tab switch
        {
            "all" => all,
            "cancelled" => cancelled,
            _ => upcoming
        };

        return View(new PatientAppointmentsViewModel
        {
            ActiveTab = tab is "all" or "cancelled" ? tab : "upcoming",
            NowVietnam = now,
            UpcomingCount = upcoming.Count,
            AllCount = all.Count,
            CancelledCount = cancelled.Count,
            WaitlistCount = waitlist.Count(w => w.Status == "Waiting"),
            Visits = filtered
        });
    }

    [HttpGet("/Appointments/Ticket/{id:int}")]
    public async Task<IActionResult> Ticket(int id, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");

        var res = await bookingUseCase.GetVisitForActorAsync(actor, id, ct);
        if (!res.Success || res.Value is null)
        {
            if (res.ErrorCode == AppErrorCode.Forbidden) return RedirectToAction("AccessDenied", "Account");
            TempData["ToastError"] = res.ErrorMessage;
            return RedirectToAction(nameof(Index));
        }

        var v = res.Value;
        var inv = CultureInfo.InvariantCulture;
        var qrPayload = $"CAREFLOW|{v.BookingCode}|{v.Start.ToString("yyyy-MM-dd HH:mm", inv)}|{v.ClinicRoom}";
        var qrSvg = OfflineQrSvgGenerator.GenerateSvg(qrPayload, 176);

        var backUrl = actor.Role switch
        {
            UserRole.Admin or UserRole.Receptionist => Url.Action("Appointments", "Admin") ?? "/Admin/Appointments",
            UserRole.Doctor => Url.Action("Schedule", "Doctor") ?? "/Doctor/Schedule",
            _ => Url.Action("Index", "Appointments") ?? "/Appointments"
        };

        return View(new AppointmentTicketViewModel
        {
            Visit = v,
            QrSvg = qrSvg,
            NowVietnam = BookingPolicy.ToVietnamNow(clock.GetUtcNow()),
            BackUrl = backUrl
        });
    }

    [Authorize]
    [HttpGet("/Appointments/Summary/{id:int}")]
    public async Task<IActionResult> Summary(int id, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");

        var res = await bookingUseCase.GetVisitForActorAsync(actor, id, ct);
        if (!res.Success || res.Value is null)
        {
            if (res.ErrorCode == AppErrorCode.Forbidden) return RedirectToAction("AccessDenied", "Account");
            TempData["ToastError"] = res.ErrorMessage ?? "Không tìm thấy thông tin lịch khám.";
            return RedirectToAction(nameof(Index));
        }

        var visit = res.Value;
        if (visit.Status != VisitStatus.Completed)
        {
            TempData["ToastError"] = "Phiếu kết quả khám chỉ hiển thị sau khi bác sĩ hoàn tất buổi khám.";
            return RedirectToAction(nameof(Ticket), new { id = visit.Id });
        }

        var vnNow = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        bool isPatientOwner = actor.Role == UserRole.Patient;
        bool canRate = isPatientOwner
            && !visit.Rating.HasValue
            && BookingPolicy.CanSubmitFeedback(visit.Status, visit.CheckedInAtVietnam.HasValue).Allowed;
        bool canEdit = actor.Role is UserRole.Doctor or UserRole.Admin;

        return View(new ClinicalSummaryViewModel
        {
            Visit = visit,
            NowVietnam = vnNow,
            IsPatientOwner = isPatientOwner,
            CanRate = canRate,
            CanEdit = canEdit
        });
    }

    [HttpGet("/Appointments/Ics/{id:int}")]
    public async Task<IActionResult> DownloadIcs(int id, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");

        var res = await bookingUseCase.GetVisitForActorAsync(actor, id, ct);
        if (!res.Success || res.Value is null)
        {
            return res.ErrorCode == AppErrorCode.Forbidden ? Forbid() : NotFound();
        }

        var v = res.Value;
        var ics = CalendarIcsBuilder.BuildAppointmentIcs(
            v.BookingCode, v.Start, v.End, v.DoctorName, v.SpecialtyName,
            v.ClinicRoom, v.PatientName, v.Reason, clock.GetUtcNow());

        return File(Encoding.UTF8.GetBytes(ics), "text/calendar; charset=utf-8", $"{v.BookingCode}.ics");
    }

    [HttpGet("/Appointments/Waitlist")]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> Waitlist(CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        return View(new PatientWaitlistViewModel
        {
            Today = today,
            Specialties = await scheduleUseCase.GetSpecialtiesAsync(ct),
            Doctors = await scheduleUseCase.GetActiveDoctorsAsync(null, ct),
            Entries = await waitlistUseCase.GetMineAsync(actor, ct)
        });
    }

    [HttpPost("/Appointments/JoinWaitlist")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> JoinWaitlist(int specialtyId, int? doctorId, DateOnly targetDay, DaySession preferredSession = DaySession.All, string? returnUrl = null, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await waitlistUseCase.JoinAsync(actor, new JoinWaitlistCommand(specialtyId, doctorId, targetDay, preferredSession), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? $"Đã đăng ký hàng chờ ngày {targetDay:dd/MM/yyyy}! Hệ thống sẽ báo ngay khi có khung giờ trống."
            : res.ErrorMessage;
        return !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction(nameof(Waitlist));
    }

    [HttpPost("/Appointments/CancelWaitlist")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> CancelWaitlist(int waitlistId, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await waitlistUseCase.CancelAsync(actor, waitlistId, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success ? "Đã hủy đăng ký hàng chờ." : res.ErrorMessage;
        return RedirectToAction(nameof(Waitlist));
    }

    [HttpPost("/Appointments/Book")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Book(
        int doctorId, int shiftId, string startIso, string endIso, string preferredIso,
        int matchScore, string? reason, int? patientId, bool autoConfirm = false, string? returnUrl = null, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");

        var inv = CultureInfo.InvariantCulture;
        if (!DateTime.TryParseExact(startIso, "yyyy-MM-ddTHH:mm:ss", inv, DateTimeStyles.None, out var start) ||
            !DateTime.TryParseExact(endIso, "yyyy-MM-ddTHH:mm:ss", inv, DateTimeStyles.None, out var end))
        {
            TempData["ToastError"] = "Thông tin khung giờ đặt lịch không hợp lệ.";
            return LocalOrHome(returnUrl);
        }

        if (!DateTime.TryParseExact(preferredIso, "yyyy-MM-ddTHH:mm:ss", inv, DateTimeStyles.None, out var preferred))
            preferred = start;

        bool isFrontDeskOrAdmin = actor.Role is UserRole.Admin or UserRole.Receptionist;
        int targetPatientId = isFrontDeskOrAdmin
            ? (patientId ?? 0)
            : (patientId is > 0 ? patientId.Value : (actor.PatientId ?? 0));
        bool effectiveAutoConfirm = isFrontDeskOrAdmin && autoConfirm;
        var res = await bookingUseCase.CreateBookingAsync(actor, new CreateBookingCommand(
            targetPatientId, doctorId, shiftId, start, end, preferred, reason ?? "", matchScore, effectiveAutoConfirm), ct);

        if (!res.Success || res.Value is null)
        {
            TempData["ToastError"] = res.ErrorMessage ?? "Không thể đặt lịch khám.";
            return LocalOrHome(returnUrl);
        }

        TempData["ToastSuccess"] = $"Đặt lịch thành công! Mã lịch hẹn: {res.Value.BookingCode} ({start:HH:mm dd/MM/yyyy}).";
        return isFrontDeskOrAdmin ? RedirectToAction("Appointments", "Admin") : RedirectToAction(nameof(Ticket), new { id = res.Value.Id });
    }

    [HttpGet("/Appointments/Reschedule/{id:int}")]
    public async Task<IActionResult> Reschedule(int id, int? doctorId = null, string? day = null, string? preferredTime = null, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");

        var visitRes = await bookingUseCase.GetVisitForActorAsync(actor, id, ct);
        if (!visitRes.Success || visitRes.Value is null)
        {
            if (visitRes.ErrorCode == AppErrorCode.Forbidden) return RedirectToAction("AccessDenied", "Account");
            TempData["ToastError"] = visitRes.ErrorMessage;
            return RedirectToAction(nameof(Index));
        }

        var visit = visitRes.Value;
        var now = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var policy = BookingPolicy.CanReschedule(actor.Role, visit.Status, visit.Start, now);
        if (!policy.Allowed)
        {
            TempData["ToastError"] = policy.ErrorMessage;
            return actor.Role is UserRole.Admin or UserRole.Receptionist ? RedirectToAction("Appointments", "Admin") : RedirectToAction(nameof(Index));
        }

        var inv = CultureInfo.InvariantCulture;
        var targetDay = DateOnly.TryParseExact(day, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pd) ? pd : DateOnly.FromDateTime(visit.Start);
        var targetTime = TimeOnly.TryParseExact(preferredTime, "HH:mm", inv, DateTimeStyles.None, out var pt) ? pt : TimeOnly.FromDateTime(visit.Start);

        var specialtyDoctors = await scheduleUseCase.GetActiveDoctorsAsync(visit.SpecialtyId, ct);
        int? validDoc = doctorId.HasValue && specialtyDoctors.Any(d => d.Id == doctorId.Value) ? doctorId : null;
        var suggestion = await scheduleUseCase.SuggestSlotsAsync(new SearchCriteria(visit.SpecialtyId, validDoc, targetDay, targetTime), 7, 3, ct);

        return View(new ReschedulePageViewModel
        {
            CurrentVisit = visit,
            SpecialtyDoctors = specialtyDoctors,
            DoctorId = validDoc,
            Day = targetDay.ToString("yyyy-MM-dd", inv),
            PreferredTime = targetTime.ToString("HH:mm", inv),
            SuggestedSlots = suggestion.Slots,
            FallbackSlots = suggestion.FallbackSlots
        });
    }

    [HttpPost("/Appointments/Reschedule/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RescheduleConfirm(
        int id, int newDoctorId, int newShiftId, string newStartIso, string newEndIso,
        string preferredIso, int matchScore, string? concurrencyStamp, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");

        var inv = CultureInfo.InvariantCulture;
        if (!DateTime.TryParseExact(newStartIso, "yyyy-MM-ddTHH:mm:ss", inv, DateTimeStyles.None, out var start) ||
            !DateTime.TryParseExact(newEndIso, "yyyy-MM-ddTHH:mm:ss", inv, DateTimeStyles.None, out var end))
        {
            TempData["ToastError"] = "Khung giờ đổi mới không hợp lệ.";
            return RedirectToAction(nameof(Reschedule), new { id });
        }
        if (!DateTime.TryParseExact(preferredIso, "yyyy-MM-ddTHH:mm:ss", inv, DateTimeStyles.None, out var pref))
            pref = start;

        var res = await bookingUseCase.RescheduleBookingAsync(actor,
            new RescheduleBookingCommand(id, newDoctorId, newShiftId, start, end, pref, matchScore, concurrencyStamp), ct);

        if (!res.Success)
        {
            TempData["ToastError"] = res.ErrorMessage ?? "Không thể đổi lịch.";
            return RedirectToAction(nameof(Reschedule), new { id });
        }

        TempData["ToastSuccess"] = $"Đã đổi lịch hẹn thành công sang {start:HH:mm dd/MM/yyyy}!";
        return actor.Role is UserRole.Admin or UserRole.Receptionist ? RedirectToAction("Appointments", "Admin") : RedirectToAction(nameof(Index));
    }

    [HttpPost("/Appointments/Cancel")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int visitId, string? cancelReason, string? concurrencyStamp, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return RedirectToAction("Login", "Account");

        var res = await bookingUseCase.CancelBookingAsync(actor, visitId, cancelReason, concurrencyStamp, ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] =
            res.Success ? "Đã hủy lịch hẹn và giải phóng khung giờ thành công." : res.ErrorMessage;

        return RedirectToAction(nameof(Index));
    }

    [HttpPost("/Appointments/SubmitFeedback")]
    [ValidateAntiForgeryToken]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> SubmitFeedback(int visitId, int rating, string? comment, string? returnUrl = null, CancellationToken ct = default)
    {
        var actor = User.ToActorContext()!;
        var res = await feedbackUseCase.SubmitFeedbackAsync(actor, new SubmitFeedbackCommand(visitId, rating, comment), ct);
        TempData[res.Success ? "ToastSuccess" : "ToastError"] = res.Success
            ? $"Cảm ơn bạn đã đánh giá {rating}/5 sao cho trải nghiệm đặt lịch và đón tiếp!"
            : res.ErrorMessage;
        return !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction(nameof(Index), new { tab = "all" });
    }

    private IActionResult LocalOrHome(string? returnUrl) =>
        !string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl)
            ? LocalRedirect(returnUrl)
            : RedirectToAction("Index", "Home");
}
