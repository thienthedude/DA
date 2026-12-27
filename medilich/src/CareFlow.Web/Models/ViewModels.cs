using System.ComponentModel.DataAnnotations;
using CareFlow.Application.Contracts;
using CareFlow.Domain;

namespace CareFlow.Web.Models;

public sealed record RankedSlot(
    int Rank,
    Slot Slot,
    bool IsFallback = false,
    bool IsAuthenticated = false,
    bool CanBook = false,
    string? LoginUrl = null,
    string PreferredIso = "");

public sealed class PaginationModel
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 15;
    public int TotalCount { get; init; }
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize));
    public string Action { get; init; } = "";
    public string Controller { get; init; } = "";
    public Dictionary<string, string?> QueryParams { get; init; } = new();
}

public sealed class SchedulePage
{
    public IReadOnlyList<Specialty> Specialties { get; init; } = [];
    public IReadOnlyList<SpecialtySummaryBadge> SpecialtySummaries { get; init; } = [];
    public IReadOnlyList<Doctor> Doctors { get; init; } = [];
    public int SpecialtyId { get; init; }
    public int? DoctorId { get; init; }
    public string Day { get; init; } = "";
    public string PreferredTime { get; init; } = "09:00";
    public DaySession Session { get; init; } = DaySession.All;
    public SchedulingMode Mode { get; init; } = SchedulingMode.Balanced;
    public DateOnly Today { get; init; }
    public DateTime NowVietnam { get; init; }
    public long ServerUtcMs { get; init; }
    public IReadOnlyDictionary<string, string> Errors { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<Slot> Slots { get; init; } = [];
    public IReadOnlyList<Slot> FallbackSlots { get; init; } = [];
    public bool UsedFallback { get; init; }
    public IReadOnlyList<DayAvailabilityBadge> DayStrip { get; init; } = [];
    public bool IsAuthenticated { get; init; }
    public bool CanBook { get; init; }
    public bool IsAdmin { get; init; }
    public bool IsReceptionist { get; init; }
    public bool CanBookForAnyPatient => IsAdmin || IsReceptionist;
    public bool IsPatient { get; init; }
    public IReadOnlyList<PatientDto> PatientsForAdmin { get; init; } = [];
    public IReadOnlyList<BookablePatientOptionDto> BookablePatients { get; init; } = [];
    public int? PreselectedPatientId { get; init; }
    public string CurrentReturnUrl { get; init; } = "/";
}

public sealed class LoginViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập tên đăng nhập.")]
    public string UserName { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập mật khẩu.")]
    public string Password { get; set; } = "";
    public bool RememberMe { get; set; } = true;
    public string? ReturnUrl { get; set; }
    public bool ShowDemoShortcuts { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class RegisterViewModel
{
    [Required(ErrorMessage = "Vui lòng nhập tên đăng nhập.")]
    [StringLength(60, MinimumLength = 3, ErrorMessage = "Tên đăng nhập phải từ 3 đến 60 ký tự.")]
    public string UserName { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập mật khẩu.")]
    [StringLength(100, MinimumLength = 6, ErrorMessage = "Mật khẩu tối thiểu 6 ký tự.")]
    public string Password { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng xác nhận mật khẩu.")]
    [Compare(nameof(Password), ErrorMessage = "Mật khẩu xác nhận không khớp.")]
    public string ConfirmPassword { get; set; } = "";
    [Required(ErrorMessage = "Vui lòng nhập họ và tên.")]
    [StringLength(120)]
    public string FullName { get; set; } = "";
    [StringLength(24)]
    public string Phone { get; set; } = "";
    [EmailAddress(ErrorMessage = "Email không đúng định dạng.")]
    public string Email { get; set; } = "";
    public DateOnly? DateOfBirth { get; set; }
    public string Gender { get; set; } = "Nam";
    public string Address { get; set; } = "";
    public string? ReturnUrl { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class PatientAppointmentsViewModel
{
    public string ActiveTab { get; init; } = "upcoming";
    public DateTime NowVietnam { get; init; }
    public int UpcomingCount { get; init; }
    public int AllCount { get; init; }
    public int CancelledCount { get; init; }
    public int WaitlistCount { get; init; }
    public IReadOnlyList<VisitDetailDto> Visits { get; init; } = [];
}

public sealed class AppointmentTicketViewModel
{
    public VisitDetailDto Visit { get; init; } = null!;
    public string QrSvg { get; init; } = "";
    public DateTime NowVietnam { get; init; }
    public string BackUrl { get; init; } = "/Appointments";
}

public sealed class PatientWaitlistViewModel
{
    public DateOnly Today { get; init; }
    public IReadOnlyList<Specialty> Specialties { get; init; } = [];
    public IReadOnlyList<Doctor> Doctors { get; init; } = [];
    public IReadOnlyList<WaitlistEntryDto> Entries { get; init; } = [];
}

public sealed class PublicDoctorsViewModel
{
    public int? SelectedSpecialtyId { get; init; }
    public string Query { get; init; } = "";
    public IReadOnlyList<Specialty> Specialties { get; init; } = [];
    public IReadOnlyList<PublicDoctorProfileDto> Doctors { get; init; } = [];
}

public sealed class PublicLookupViewModel
{
    public string BookingCode { get; set; } = "";
    public string PhoneLast4 { get; set; } = "";
    public bool Searched { get; set; }
    public string? ErrorMessage { get; set; }
    public PublicLookupResultDto? Result { get; set; }
}

public sealed class ReschedulePageViewModel
{
    public VisitDetailDto CurrentVisit { get; init; } = null!;
    public IReadOnlyList<Doctor> SpecialtyDoctors { get; init; } = [];
    public int? DoctorId { get; init; }
    public string Day { get; init; } = "";
    public string PreferredTime { get; init; } = "09:00";
    public IReadOnlyList<Slot> SuggestedSlots { get; init; } = [];
    public IReadOnlyList<Slot> FallbackSlots { get; init; } = [];
}

public sealed class DoctorShiftsViewModel
{
    public DoctorDto Doctor { get; init; } = null!;
    public DateOnly Today { get; init; }
    public IReadOnlyList<ShiftDetailDto> Shifts { get; init; } = [];
    public IReadOnlyList<DoctorBlockoutDto> Blockouts { get; init; } = [];
}

public sealed class AdminDashboardViewModel
{
    public DashboardAnalyticsDto Analytics { get; init; } = null!;
    public IReadOnlyList<SpecialtyDto> Specialties { get; init; } = [];
    public int? SelectedSpecialtyId { get; init; }
}

public sealed class AdminAppointmentsViewModel
{
    public string Query { get; init; } = "";
    public int? SpecialtyId { get; init; }
    public int? DoctorId { get; init; }
    public string Status { get; init; } = "all";
    public string SortBy { get; init; } = "start_desc";
    public DateOnly FromDay { get; init; }
    public DateOnly ToDay { get; init; }
    public DateTime NowVietnam { get; init; }
    public IReadOnlyList<SpecialtyDto> Specialties { get; init; } = [];
    public IReadOnlyList<DoctorDto> Doctors { get; init; } = [];
    public IReadOnlyList<VisitDetailDto> Visits { get; init; } = [];
    public PaginationModel Pagination { get; init; } = new();
}

public sealed class AdminDoctorsViewModel
{
    public int? SpecialtyId { get; init; }
    public IReadOnlyList<SpecialtyDto> Specialties { get; init; } = [];
    public IReadOnlyList<DoctorDto> Doctors { get; init; } = [];
}

public sealed class AdminPatientsViewModel
{
    public string Query { get; init; } = "";
    public IReadOnlyList<PatientDto> Patients { get; init; } = [];
    public PaginationModel Pagination { get; init; } = new();
}

public sealed class AdminShiftsViewModel
{
    public int? DoctorId { get; init; }
    public DateOnly FromDay { get; init; }
    public DateOnly Today { get; init; }
    public IReadOnlyList<DoctorDto> Doctors { get; init; } = [];
    public IReadOnlyList<ShiftDetailDto> Shifts { get; init; } = [];
    public IReadOnlyList<DoctorBlockoutDto> Blockouts { get; init; } = [];
    public PaginationModel Pagination { get; init; } = new();
}

public sealed class AdminUsersViewModel
{
    public string RoleFilter { get; init; } = "all";
    public string Query { get; init; } = "";
    public int CurrentUserId { get; init; }
    public IReadOnlyList<AppUserDto> Users { get; init; } = [];
    public PaginationModel Pagination { get; init; } = new();
}

public sealed class AdminAuditLogsViewModel
{
    public string EntityType { get; init; } = "all";
    public string Query { get; init; } = "";
    public DateTime GeneratedAtVietnam { get; init; }
    public IReadOnlyList<AuditLogDto> Logs { get; init; } = [];
    public PaginationModel Pagination { get; init; } = new();
}

public sealed class CheckInDeskViewModel
{
    public string CodeInput { get; init; } = "";
    public DateOnly Today { get; init; }
    public DateTime NowVietnam { get; init; }
    public CheckInTicketResultDto? LastResult { get; init; }
    public string? ErrorMessage { get; init; }
    public IReadOnlyList<RoomQueueBoardDto> RoomBoards { get; init; } = [];
    public IReadOnlyList<PendingCheckInDto> PendingCheckIns { get; init; } = [];
    public IReadOnlyList<Specialty> Specialties { get; init; } = [];
    public IReadOnlyList<Doctor> Doctors { get; init; } = [];
    public IReadOnlyList<PatientDto> PatientsForWalkIn { get; init; } = [];
}

public sealed class ClinicalSummaryViewModel
{
    public required VisitDetailDto Visit { get; init; }
    public DateTime NowVietnam { get; init; }
    public bool IsPatientOwner { get; init; }
    public bool CanRate { get; init; }
    public bool CanEdit { get; init; }
}

public sealed class QueueBoardViewModel
{
    public DateOnly Day { get; init; }
    public DateTime NowVietnam { get; init; }
    public long ServerUtcMs { get; init; }
    public IReadOnlyList<RoomQueueBoardDto> Rooms { get; init; } = [];
}

public sealed class AdminOutboxViewModel
{
    public string ChannelFilter { get; init; } = "all";
    public DateTime GeneratedAtVietnam { get; init; }
    public IReadOnlyList<OutboxMessageDto> Messages { get; init; } = [];
}

public sealed class FamilyDependentsViewModel
{
    public IReadOnlyList<FamilyDependentDto> Dependents { get; init; } = [];
}

public sealed class AdminSystemToolsViewModel
{
    public SystemStatusDto Status { get; init; } = null!;
    public DateTime NowVietnam { get; init; }
}
