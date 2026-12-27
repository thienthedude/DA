using System.Globalization;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Api;

[ApiController]
[Route("api/v1")]
[Produces("application/json")]
public sealed class CareFlowApiController(
    IScheduleUseCase scheduleUseCase,
    IBookingUseCase bookingUseCase,
    IClinicAdminUseCase clinicAdminUseCase,
    IAnalyticsUseCase analyticsUseCase,
    IAuditLogUseCase auditLogUseCase,
    INotificationUseCase notificationUseCase,
    IWaitlistUseCase waitlistUseCase,
    IQuickSearchUseCase quickSearchUseCase,
    IQueueUseCase queueUseCase,
    IOutboxUseCase outboxUseCase,
    IFeedbackUseCase feedbackUseCase,
    IChatAssistantUseCase chatAssistantUseCase,
    TimeProvider clock) : ControllerBase
{
    [HttpGet("time")]
    public IActionResult GetServerTime()
    {
        var utc = clock.GetUtcNow();
        var vn = BookingPolicy.ToVietnamNow(utc);
        return Ok(new
        {
            timezone = "Asia/Ho_Chi_Minh (UTC+7)",
            serverUtcMs = utc.ToUnixTimeMilliseconds(),
            vietnamIso = vn.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            formattedDate = vn.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            formattedTime = vn.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
        });
    }

    [HttpGet("schedule/specialties")]
    public async Task<IActionResult> GetSpecialties(CancellationToken ct) =>
        Ok(await scheduleUseCase.GetSpecialtiesAsync(ct));

    [HttpGet("schedule/doctors")]
    public async Task<IActionResult> GetDoctors([FromQuery] int? specialtyId, CancellationToken ct) =>
        Ok(await scheduleUseCase.GetActiveDoctorsAsync(specialtyId, ct));

    [HttpGet("schedule/slots")]
    public async Task<IActionResult> SuggestSlots(
        [FromQuery] int specialtyId,
        [FromQuery] int? doctorId,
        [FromQuery] string? day,
        [FromQuery] string? preferredTime,
        [FromQuery] string? session,
        [FromQuery] string? mode,
        CancellationToken ct)
    {
        var inv = CultureInfo.InvariantCulture;
        var utc = clock.GetUtcNow();
        var nowVn = BookingPolicy.ToVietnamNow(utc);
        var today = DateOnly.FromDateTime(nowVn);

        var specialties = await scheduleUseCase.GetSpecialtiesAsync(ct);
        if (!specialties.Any(s => s.Id == specialtyId))
            return BadRequest(new { error = "Chuyên khoa không tồn tại." });

        var doctors = await scheduleUseCase.GetActiveDoctorsAsync(specialtyId, ct);
        if (doctorId.HasValue && !doctors.Any(d => d.Id == doctorId.Value))
            return BadRequest(new { error = "Bác sĩ không thuộc chuyên khoa đã chọn." });

        if (!DateOnly.TryParseExact(day ?? today.AddDays(1).ToString("yyyy-MM-dd", inv), "yyyy-MM-dd", inv, DateTimeStyles.None, out var parsedDay))
            return BadRequest(new { error = "Định dạng ngày phải là yyyy-MM-dd." });

        if (!TimeOnly.TryParseExact(preferredTime ?? "09:00", "HH:mm", inv, DateTimeStyles.None, out var parsedTime))
            return BadRequest(new { error = "Định dạng giờ phải là HH:mm." });

        var parsedSession = Enum.TryParse<DaySession>(session, true, out var s) ? s : DaySession.All;
        var parsedMode = Enum.TryParse<SchedulingMode>(mode, true, out var m) ? m : SchedulingMode.Balanced;

        var suggestion = await scheduleUseCase.SuggestSlotsAsync(
            new SearchCriteria(specialtyId, doctorId, parsedDay, parsedTime, parsedSession, parsedMode), fallbackDays: 7, maxFallbackSlots: 3, ct);
        var strip = await scheduleUseCase.GetDayStripAvailabilityAsync(specialtyId, doctorId, today, daysCount: 7, parsedSession, ct);

        return Ok(new
        {
            generatedAtVietnam = nowVn.ToString("dd/MM/yyyy HH:mm:ss", inv),
            serverUtcMs = utc.ToUnixTimeMilliseconds(),
            criteria = new { specialtyId, doctorId, day = parsedDay.ToString("yyyy-MM-dd", inv), preferredTime = parsedTime.ToString("HH:mm", inv), session = parsedSession.ToString(), mode = parsedMode.ToString() },
            totalAvailable = suggestion.Slots.Count,
            usedFallback = suggestion.UsedFallback,
            dayStrip = strip.Select(b => new { day = b.Day.ToString("yyyy-MM-dd", inv), freeSlotsCount = b.FreeSlotsCount }),
            slots = suggestion.Slots,
            fallbackSlots = suggestion.FallbackSlots
        });
    }

    [HttpGet("lookup")]
    public async Task<IActionResult> PublicLookup([FromQuery] string bookingCode, [FromQuery] string phoneLast4, CancellationToken ct)
    {
        var res = await bookingUseCase.PublicLookupAsync(bookingCode, phoneLast4, ct);
        return res.Success ? Ok(res.Value) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    [HttpGet("bookings/mine")]
    [Authorize]
    public async Task<IActionResult> GetMyBookings(CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        var visits = await bookingUseCase.GetPatientVisitsAsync(actor, ct);
        return Ok(visits);
    }

    public sealed record CreateBookingApiBody(int PatientId, int DoctorId, int ShiftId, DateTime Start, DateTime End, DateTime? PreferredAt, string? Reason, int MatchScore = 100, bool AutoConfirm = false);
    public sealed record RescheduleApiBody(int NewDoctorId, int NewShiftId, DateTime NewStart, DateTime NewEnd, DateTime? PreferredAt, int MatchScore = 100, string? ConcurrencyStamp = null);
    public sealed record CancelApiBody(string? CancelReason, string? ConcurrencyStamp = null);
    public sealed record ConfirmApiBody(string? ConcurrencyStamp = null);
    public sealed record JoinWaitlistApiBody(int SpecialtyId, int? DoctorId, string TargetDay, string? PreferredSession);
    public sealed record QueueCheckInApiBody(string CodeOrQr);
    public sealed record SubmitFeedbackApiBody(int VisitId, int Rating, string? Comment);

    [HttpPost("bookings")]
    [Authorize]
    public async Task<IActionResult> CreateBooking([FromBody] CreateBookingApiBody body, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();

        var res = await bookingUseCase.CreateBookingAsync(actor, new CreateBookingCommand(
            body.PatientId, body.DoctorId, body.ShiftId, body.Start, body.End,
            body.PreferredAt ?? body.Start, body.Reason ?? "", body.MatchScore, body.AutoConfirm), ct);

        if (!res.Success) return MapError(res.ErrorCode, res.ErrorMessage);
        return Created($"/api/v1/bookings/{res.Value!.Id}", res.Value);
    }

    [HttpPut("bookings/{id:int}/reschedule")]
    [Authorize]
    public async Task<IActionResult> RescheduleBooking(int id, [FromBody] RescheduleApiBody body, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();

        var res = await bookingUseCase.RescheduleBookingAsync(actor, new RescheduleBookingCommand(
            id, body.NewDoctorId, body.NewShiftId, body.NewStart, body.NewEnd,
            body.PreferredAt ?? body.NewStart, body.MatchScore, body.ConcurrencyStamp), ct);

        if (!res.Success) return MapError(res.ErrorCode, res.ErrorMessage);
        return Ok(res.Value);
    }

    [HttpPost("bookings/{id:int}/confirm")]
    [Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> ConfirmBooking(int id, [FromBody] ConfirmApiBody? body, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();

        var res = await bookingUseCase.ConfirmBookingAsync(actor, id, body?.ConcurrencyStamp, ct);
        return res.Success ? Ok(new { confirmed = true, id }) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    [HttpPost("bookings/{id:int}/cancel")]
    [Authorize]
    public async Task<IActionResult> CancelBooking(int id, [FromBody] CancelApiBody? body, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();

        var res = await bookingUseCase.CancelBookingAsync(actor, id, body?.CancelReason, body?.ConcurrencyStamp, ct);
        return res.Success ? Ok(new { cancelled = true, id }) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    [HttpPost("bookings/{id:int}/checkin")]
    [Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CheckInBooking(int id, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();

        var res = await bookingUseCase.CheckInVisitAsync(actor, id, ct);
        return res.Success ? Ok(new { checkedIn = true, id }) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    // ---- Notifications (US-11) ----
    [HttpGet("notifications")]
    [Authorize]
    public async Task<IActionResult> GetNotifications([FromQuery] int take = 20, CancellationToken ct = default)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        var items = await notificationUseCase.GetForUserAsync(actor, take, ct);
        var unread = await notificationUseCase.GetUnreadCountAsync(actor, ct);
        return Ok(new { unreadCount = unread, items });
    }

    [HttpPost("notifications/{id:int}/read")]
    [Authorize]
    public async Task<IActionResult> MarkNotificationRead(int id, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        var res = await notificationUseCase.MarkAsReadAsync(actor, id, ct);
        return res.Success ? Ok(new { read = true, id }) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    [HttpPost("notifications/read-all")]
    [Authorize]
    public async Task<IActionResult> MarkAllNotificationsRead(CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        await notificationUseCase.MarkAllAsReadAsync(actor, ct);
        return Ok(new { readAll = true });
    }

    // ---- Global Quick Search Ctrl+K (US-03) ----
    [HttpGet("search/quick")]
    [Authorize]
    public async Task<IActionResult> QuickSearch([FromQuery] string? q, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        var items = await quickSearchUseCase.SearchAsync(actor, q ?? "", ct);
        return Ok(items);
    }

    // ---- Smart Waitlist (US-07) ----
    [HttpPost("waitlist")]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> JoinWaitlist([FromBody] JoinWaitlistApiBody body, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        if (!DateOnly.TryParseExact(body.TargetDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return BadRequest(new { error = "Định dạng ngày không hợp lệ (yyyy-MM-dd)." });
        var sess = Enum.TryParse<DaySession>(body.PreferredSession, true, out var s) ? s : DaySession.All;
        var res = await waitlistUseCase.JoinAsync(actor, new JoinWaitlistCommand(body.SpecialtyId, body.DoctorId, day, sess), ct);
        return res.Success ? Created("/Appointments/Waitlist", res.Value) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    // ---- Patient Summary Drawer (FrontDeskOrAdmin) ----
    [HttpGet("admin/patients/{id:int}/summary")]
    [Authorize(Policy = "FrontDeskOrAdmin")]
    public async Task<IActionResult> GetPatient360(int id, CancellationToken ct)
    {
        var res = await clinicAdminUseCase.GetPatient360Async(id, ct);
        return res.Success ? Ok(res.Value) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    [HttpGet("analytics/dashboard")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetDashboardAnalytics(
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] int? specialtyId,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var inv = CultureInfo.InvariantCulture;
        var fromDay = DateOnly.TryParseExact(from, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pf) ? pf : today.AddDays(-2);
        var toDay = DateOnly.TryParseExact(to, "yyyy-MM-dd", inv, DateTimeStyles.None, out var pt) ? pt : today.AddDays(6);

        return Ok(await analyticsUseCase.GetDashboardAsync(fromDay, toDay, specialtyId, ct));
    }

    [HttpGet("audit/recent")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetRecentAudit([FromQuery] int take = 50, [FromQuery] string? entityType = null, [FromQuery] string? q = null, CancellationToken ct = default) =>
        Ok(await auditLogUseCase.GetRecentLogsAsync(take, entityType, q, ct));

    // ---- Queue & Check-In Desk (US-13) ----
    [HttpGet("queue/board")]
    public async Task<IActionResult> GetQueueBoard([FromQuery] string? day = null, CancellationToken ct = default)
    {
        DateOnly? parsedDay = DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
        var rooms = await queueUseCase.GetLiveQueueBoardAsync(parsedDay, ct);
        var nowVn = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        return Ok(new
        {
            day = (parsedDay ?? DateOnly.FromDateTime(nowVn)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            generatedAtVietnam = nowVn.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture),
            rooms
        });
    }

    [HttpPost("queue/checkin")]
    [Authorize(Policy = "StaffOnly")]
    public async Task<IActionResult> CheckInByCode([FromBody] QueueCheckInApiBody body, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        var res = await queueUseCase.CheckInByCodeAsync(actor, body.CodeOrQr, ct);
        return res.Success ? Ok(res.Value) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    // ---- Automated Reminder Outbox (US-14) ----
    [HttpPost("outbox/run-reminders")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> RunReminders(CancellationToken ct)
    {
        var result = await outboxUseCase.RunDueRemindersAsync(ct);
        return Ok(result);
    }

    // ---- Administrative Service Rating (US-17) ----
    [HttpPost("feedback")]
    [Authorize(Policy = "PatientOnly")]
    public async Task<IActionResult> SubmitFeedback([FromBody] SubmitFeedbackApiBody body, CancellationToken ct)
    {
        var actor = User.ToActorContext();
        if (actor is null) return Unauthorized();
        var res = await feedbackUseCase.SubmitFeedbackAsync(actor, new SubmitFeedbackCommand(body.VisitId, body.Rating, body.Comment), ct);
        return res.Success ? Ok(new { rated = true, visitId = body.VisitId, rating = body.Rating }) : MapError(res.ErrorCode, res.ErrorMessage);
    }

    // ---- Scheduling Assistant (CareFlow v5) ----
    [HttpPost("assistant/chat")]
    public async Task<IActionResult> AskAssistant([FromBody] ChatAssistantRequest? request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Message))
            return BadRequest(new { error = "Vui lòng nhập nội dung câu hỏi." });

        var actor = User.ToActorContext();
        var clientKey = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "local";
        var res = await chatAssistantUseCase.AskAsync(actor, request, clientKey, ct);
        if (!res.Success || res.Value is null)
        {
            return res.ErrorCode switch
            {
                AppErrorCode.RateLimited => StatusCode(StatusCodes.Status429TooManyRequests, new { error = res.ErrorMessage }),
                AppErrorCode.Validation => BadRequest(new { error = res.ErrorMessage }),
                _ => StatusCode(StatusCodes.Status500InternalServerError, new { error = res.ErrorMessage ?? "Không thể xử lý yêu cầu lúc này." })
            };
        }
        return Ok(res.Value);
    }

    private ObjectResult MapError(AppErrorCode code, string? message) => code switch
    {
        AppErrorCode.NotFound => NotFound(new { code = code.ToString(), error = message }),
        AppErrorCode.Forbidden => StatusCode(StatusCodes.Status403Forbidden, new { code = code.ToString(), error = message }),
        AppErrorCode.Conflict or AppErrorCode.ConcurrencyConflict => Conflict(new { code = code.ToString(), error = message }),
        _ => BadRequest(new { code = code.ToString(), error = message })
    };
}
