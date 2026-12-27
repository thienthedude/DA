using System.Globalization;
using CareFlow.Application.Contracts;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Web.Models;
using CareFlow.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CareFlow.Web.Controllers;

[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class HomeController(
    TimeProvider clock,
    IScheduleUseCase scheduleUseCase,
    IClinicAdminUseCase clinicAdminUseCase,
    IFamilyUseCase familyUseCase,
    ILogger<HomeController> logger) : Controller
{
    [HttpGet("/")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        IReadOnlyList<Specialty> specialties;
        IReadOnlyList<Doctor> doctors;
        try
        {
            specialties = await scheduleUseCase.GetSpecialtiesAsync(ct);
            doctors = await scheduleUseCase.GetActiveDoctorsAsync(null, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Không thể đọc dữ liệu lịch khám CareFlow.");
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return View("Unavailable");
        }

        if (specialties.Count == 0)
        {
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return View("Unavailable");
        }

        var utc = clock.GetUtcNow();
        var now = BookingPolicy.ToVietnamNow(utc);
        var today = DateOnly.FromDateTime(now);
        var culture = CultureInfo.InvariantCulture;
        var errors = new Dictionary<string, string>();
        var query = Request.Query;
        bool initial = !new[] { "specialtyId", "doctorId", "day", "preferredTime", "session", "mode" }.Any(query.ContainsKey);

        string Read(string key, string fallback = "")
        {
            if (initial) return fallback;
            var values = query[key];
            if (values.Count > 1) errors[key] = "Chỉ chọn một giá trị cho mục này.";
            return values.FirstOrDefault() ?? fallback;
        }

        string specialty = Read("specialtyId", specialties.First().Id.ToString(culture));
        string doctor = Read("doctorId", "");
        string day = Read("day", today.AddDays(1).ToString("yyyy-MM-dd", culture));
        string time = Read("preferredTime", "09:00");
        string sessionStr = Read("session", "All");
        string modeStr = Read("mode", "Balanced");

        if (!int.TryParse(specialty, NumberStyles.None, culture, out int specialtyId)
            || !specialties.Any(s => s.Id == specialtyId))
        {
            errors.TryAdd("specialtyId", "Chọn một chuyên khoa có trong danh sách.");
        }

        int? doctorId = null;
        if (doctor.Length > 0)
        {
            if (int.TryParse(doctor, NumberStyles.None, culture, out int id)
                && doctors.Any(d => d.Id == id && d.SpecialtyId == specialtyId))
            {
                doctorId = id;
            }
            else
            {
                errors.TryAdd("doctorId", "Chọn bác sĩ thuộc chuyên khoa đã chọn.");
            }
        }

        if (!DateOnly.TryParseExact(day, "yyyy-MM-dd", culture, DateTimeStyles.None, out var selectedDay))
            errors.TryAdd("day", "Nhập ngày hợp lệ theo định dạng năm-tháng-ngày.");

        if (!TimeOnly.TryParseExact(time, "HH:mm", culture, DateTimeStyles.None, out var preferredTime))
            errors.TryAdd("preferredTime", "Nhập giờ từ 00:00 đến 23:59 theo định dạng giờ:phút.");

        var parsedSession = Enum.TryParse<DaySession>(sessionStr, true, out var sEnum) ? sEnum : DaySession.All;
        var parsedMode = Enum.TryParse<SchedulingMode>(modeStr, true, out var mEnum) ? mEnum : SchedulingMode.Balanced;

        SuggestionResult suggestion = new([], [], false);
        IReadOnlyList<DayAvailabilityBadge> dayStrip = [];
        IReadOnlyList<SpecialtySummaryBadge> specSummaries = [];

        if (errors.Count == 0)
        {
            suggestion = await scheduleUseCase.SuggestSlotsAsync(new SearchCriteria(specialtyId, doctorId, selectedDay, preferredTime, parsedSession, parsedMode), 7, 3, ct);
            dayStrip = await scheduleUseCase.GetDayStripAvailabilityAsync(specialtyId, doctorId, today, 7, parsedSession, ct);
            specSummaries = await scheduleUseCase.GetSpecialtySummariesAsync(selectedDay, parsedSession, ct);
        }
        else
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            if (specialties.Any(s => s.Id == specialtyId))
                dayStrip = await scheduleUseCase.GetDayStripAvailabilityAsync(specialtyId, null, today, 7, parsedSession, ct);
            specSummaries = await scheduleUseCase.GetSpecialtySummariesAsync(today.AddDays(1), DaySession.All, ct);
        }

        bool isAuth = User.Identity?.IsAuthenticated == true;
        bool isAdmin = User.IsInRole("Admin");
        bool isReceptionist = User.IsInRole("Receptionist");
        bool isPatient = User.IsInRole("Patient");
        bool canBook = isPatient || isAdmin || isReceptionist;

        var actor = User.ToActorContext();
        IReadOnlyList<PatientDto> patientsForAdmin = (isAdmin || isReceptionist)
            ? await clinicAdminUseCase.GetPatientsAsync(null, 200, ct)
            : [];
        IReadOnlyList<BookablePatientOptionDto> bookablePatients = isPatient && actor is not null
            ? await familyUseCase.GetBookablePatientsAsync(actor, ct)
            : [];
        int? preselectedPatientId = int.TryParse(query["patientId"].FirstOrDefault(), NumberStyles.None, culture, out var pid) ? pid : null;

        var returnUrl = $"{Request.Path}{Request.QueryString}";

        return View(new SchedulePage
        {
            Specialties = specialties,
            SpecialtySummaries = specSummaries,
            Doctors = doctors,
            SpecialtyId = specialtyId,
            DoctorId = doctorId,
            Day = day,
            PreferredTime = time,
            Session = parsedSession,
            Mode = parsedMode,
            Today = today,
            NowVietnam = now,
            ServerUtcMs = utc.ToUnixTimeMilliseconds(),
            Errors = errors,
            Slots = suggestion.Slots,
            FallbackSlots = suggestion.FallbackSlots,
            UsedFallback = suggestion.UsedFallback,
            DayStrip = dayStrip,
            IsAuthenticated = isAuth,
            CanBook = canBook,
            IsAdmin = isAdmin,
            IsReceptionist = isReceptionist,
            IsPatient = isPatient,
            PatientsForAdmin = patientsForAdmin,
            BookablePatients = bookablePatients,
            PreselectedPatientId = preselectedPatientId,
            CurrentReturnUrl = string.IsNullOrWhiteSpace(returnUrl) ? "/" : returnUrl
        });
    }

    [HttpGet("/Home/Error")]
    [AllowAnonymous]
    public IActionResult Error()
    {
        Response.StatusCode = StatusCodes.Status500InternalServerError;
        return View();
    }
}
