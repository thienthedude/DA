using CareFlow.Domain;

namespace CareFlow.Application.Contracts;

public sealed record DayAvailabilityBadge(DateOnly Day, int FreeSlotsCount);

public sealed record SpecialtySummaryBadge(
    int Id,
    string Name,
    string Code,
    int DoctorCount,
    int FreeSlotsCount);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize));
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < TotalPages;
}

public sealed record AuthenticatedUserDto(
    int Id,
    string UserName,
    string FullName,
    string Email,
    string RoleCode,
    UserRole Role,
    int? DoctorId,
    int? PatientId);

public sealed record UserProfileDto(
    int UserId,
    string UserName,
    string RoleCode,
    string FullName,
    string Email,
    int? PatientId,
    DateOnly? DateOfBirth,
    string Gender,
    string Phone,
    string Address,
    string Notes,
    string? DoctorTitle,
    string? DoctorSpecialty,
    string? DoctorRoom,
    int DoctorYearsExperience);

public sealed record SpecialtyDto(
    int Id,
    string Name,
    string Code,
    string Description,
    string IconKey,
    int DoctorCount,
    string ConcurrencyStamp);

public sealed record DoctorDto(
    int Id,
    int SpecialtyId,
    string SpecialtyName,
    string Name,
    string Title,
    int YearsExperience,
    string ClinicRoom,
    string Bio,
    bool IsActive,
    string? UserName,
    string ConcurrencyStamp);

public sealed record PatientDto(
    int Id,
    string Name,
    DateOnly? DateOfBirth,
    string Gender,
    string Phone,
    string Email,
    string Address,
    string Notes,
    int TotalVisits,
    int ActiveVisits,
    string? UserName,
    string ConcurrencyStamp);

public sealed record ShiftDetailDto(
    int Id,
    int DoctorId,
    string DoctorName,
    string SpecialtyName,
    DateTime Start,
    DateTime End,
    int DurationMinutes,
    string ClinicRoom,
    int TotalCapacity,
    int ActiveBookings,
    int TotalVisits,
    string ConcurrencyStamp);

public sealed record VisitDetailDto(
    int Id,
    string BookingCode,
    int PatientId,
    string PatientName,
    string PatientPhone,
    string PatientGender,
    DateOnly? PatientDateOfBirth,
    int DoctorId,
    string DoctorName,
    string DoctorTitle,
    int SpecialtyId,
    string SpecialtyName,
    int ShiftId,
    string ClinicRoom,
    DateTime Start,
    DateTime End,
    DateTime PreferredAt,
    VisitStatus Status,
    string Reason,
    string? CancelReason,
    int MatchScore,
    DateTime CreatedAtVietnam,
    DateTime UpdatedAtVietnam,
    string ConcurrencyStamp,
    DateTime? CheckedInAtVietnam = null,
    int? QueueNumber = null,
    int? Rating = null,
    string? RatingComment = null,
    DateTime? StartedAtVietnam = null,
    DateTime? CompletedAtVietnam = null,
    string? Diagnosis = null,
    string? DoctorAdvice = null,
    DateOnly? FollowUpDate = null);

public sealed record DoctorScheduleOverviewDto(
    DoctorDto Doctor,
    DateOnly FromDay,
    DateOnly ToDay,
    DateTime NowVietnam,
    int TodayVisitsCount,
    int PendingCount,
    int ConfirmedCount,
    int UpcomingShiftsCount,
    IReadOnlyList<VisitDetailDto> Visits,
    int InProgressCount = 0,
    int CompletedCount = 0,
    int NoShowCount = 0);

public sealed record AppUserDto(
    int Id,
    string UserName,
    string FullName,
    string Email,
    string RoleCode,
    bool IsEnabled,
    DateTime CreatedAtVietnam);

public sealed record AuditLogDto(
    int Id,
    DateTime OccurredAtVietnam,
    string ActorUserName,
    string ActorRole,
    string Action,
    string EntityType,
    string EntityRef,
    string Summary);

public sealed record DailyVisitStat(
    DateOnly Day,
    int Pending,
    int Confirmed,
    int Cancelled,
    int Completed = 0,
    int NoShow = 0,
    int InProgress = 0)
{
    public int Total => Pending + Confirmed + InProgress + Cancelled + Completed + NoShow;
}

public sealed record SpecialtyStat(int SpecialtyId, string SpecialtyName, int Total, int Confirmed, int Pending, int Cancelled);

public sealed record DoctorPerformanceStat(
    int DoctorId,
    string DoctorName,
    string SpecialtyName,
    int TotalShifts,
    int TotalCapacitySlots,
    int ActiveVisits,
    int ConfirmedVisits,
    int CancelledVisits,
    double UtilizationPercent);

public sealed record DashboardAnalyticsDto(
    DateOnly FromDay,
    DateOnly ToDay,
    DateTime GeneratedAtVietnam,
    int TotalVisits,
    int PendingCount,
    int ConfirmedCount,
    int CancelledCount,
    int TotalPatients,
    int TotalDoctors,
    int TotalSpecialties,
    int TotalShiftsInRange,
    double UtilizationPercent,
    double CancellationRatePercent,
    double AverageMatchScore,
    IReadOnlyList<DailyVisitStat> DailyTrend,
    IReadOnlyList<SpecialtyStat> BySpecialty,
    IReadOnlyList<DoctorPerformanceStat> DoctorPerformance,
    double AverageRating = 0,
    int RatedVisitsCount = 0,
    IReadOnlyList<HeatmapCellDto>? PeakHeatmap = null,
    int CompletedCount = 0,
    int NoShowCount = 0,
    int InProgressCount = 0);

public sealed record BulkShiftResult(int CreatedCount, int SkippedOverlapCount);

// ---- Commands & Queries ----
public sealed record CreateBookingCommand(
    int PatientId,
    int DoctorId,
    int ShiftId,
    DateTime Start,
    DateTime End,
    DateTime PreferredAt,
    string Reason,
    int MatchScore = 100,
    bool AutoConfirm = false);

public sealed record RescheduleBookingCommand(
    int VisitId,
    int NewDoctorId,
    int NewShiftId,
    DateTime NewStart,
    DateTime NewEnd,
    DateTime PreferredAt,
    int MatchScore = 100,
    string? ExpectedConcurrencyStamp = null);

public sealed record RegisterPatientCommand(
    string UserName,
    string Password,
    string FullName,
    string Phone,
    string Email,
    DateOnly? DateOfBirth,
    string Gender,
    string Address);

public sealed record UpdateOwnProfileCommand(
    string FullName,
    DateOnly? DateOfBirth,
    string Gender,
    string Phone,
    string Email,
    string Address,
    string Notes);

public sealed record SaveSpecialtyCommand(string Name, string Code, string Description, string IconKey, string? ExpectedConcurrencyStamp = null);
public sealed record SaveDoctorCommand(int SpecialtyId, string Name, string Title, int YearsExperience, string ClinicRoom, string Bio, bool IsActive, string? NewUserName = null, string? NewPassword = null, string? ExpectedConcurrencyStamp = null);
public sealed record SavePatientCommand(string Name, DateOnly? DateOfBirth, string Gender, string Phone, string Email, string Address, string Notes, string? ExpectedConcurrencyStamp = null);
public sealed record SaveShiftCommand(int DoctorId, DateOnly Day, TimeOnly StartTime, TimeOnly EndTime, int DurationMinutes, string ClinicRoom, string? ExpectedConcurrencyStamp = null);
public sealed record BulkShiftCommand(int DoctorId, DateOnly FromDay, DateOnly ToDay, int[] DaysOfWeek, TimeOnly StartTime, TimeOnly EndTime, int DurationMinutes, string ClinicRoom);

public sealed record AppointmentFilterQuery(
    DateOnly FromDay,
    DateOnly ToDay,
    string? Query = null,
    int? SpecialtyId = null,
    int? DoctorId = null,
    string Status = "all",
    string SortBy = "start_desc");

// ---- CareFlow v2 DTOs & Commands (US-03..US-12) ----
public sealed record NotificationDto(
    int Id,
    string Title,
    string Body,
    string? LinkUrl,
    string Category,
    bool IsRead,
    DateTime CreatedAtVietnam);

public sealed record WaitlistEntryDto(
    int Id,
    int PatientId,
    string PatientName,
    int SpecialtyId,
    string SpecialtyName,
    int? DoctorId,
    string? DoctorName,
    DateOnly TargetDay,
    DaySession PreferredSession,
    string Status,
    DateTime CreatedAtVietnam,
    DateTime? NotifiedAtVietnam);

public sealed record JoinWaitlistCommand(
    int SpecialtyId,
    int? DoctorId,
    DateOnly TargetDay,
    DaySession PreferredSession = DaySession.All);

public sealed record DoctorBlockoutDto(
    int Id,
    int DoctorId,
    string DoctorName,
    string SpecialtyName,
    DateTime Start,
    DateTime End,
    string Reason,
    DateTime CreatedAtVietnam);

public sealed record CreateBlockoutCommand(
    int DoctorId,
    DateOnly Day,
    TimeOnly StartTime,
    TimeOnly EndTime,
    string Reason);

public sealed record Patient360Dto(
    PatientDto Patient,
    int ConfirmedCount,
    int PendingCount,
    int CancelledCount,
    int CheckedInCount,
    IReadOnlyList<VisitDetailDto> RecentVisits);

public sealed record PublicDoctorProfileDto(
    int Id,
    int SpecialtyId,
    string SpecialtyName,
    string Name,
    string Title,
    int YearsExperience,
    string ClinicRoom,
    string Bio,
    int FreeSlotsNext7Days,
    DateTime? NextAvailableSlot);

public sealed record PublicLookupResultDto(
    string BookingCode,
    VisitStatus Status,
    DateTime Start,
    DateTime End,
    string DoctorName,
    string DoctorTitle,
    string SpecialtyName,
    string ClinicRoom,
    string MaskedPatientName,
    DateTime? CheckedInAtVietnam,
    int? QueueNumber = null,
    DateTime? CompletedAtVietnam = null);

public sealed record QuickSearchItemDto(
    string Group,
    string Title,
    string Subtitle,
    string Url,
    string Badge);

public sealed record BatchConfirmResultDto(int ConfirmedCount, int SkippedCount);

// ---- CareFlow v3 DTOs & Commands (US-13..US-18) ----
public sealed record HeatmapCellDto(int DayOfWeek, int Hour, int VisitCount);

public sealed record QueueEntryDto(
    int VisitId,
    string BookingCode,
    int QueueNumber,
    string ClinicRoom,
    string DoctorName,
    string SpecialtyName,
    string MaskedPatientName,
    DateTime SlotStart,
    DateTime CheckedInAtVietnam,
    int EstimatedWaitMinutes,
    bool IsInProgress = false,
    DateTime? StartedAtVietnam = null);

public sealed record RoomQueueBoardDto(
    string ClinicRoom,
    string DoctorName,
    string SpecialtyName,
    QueueEntryDto? CurrentServing,
    IReadOnlyList<QueueEntryDto> WaitingList,
    bool IsServingActive = false);

public sealed record CheckInTicketResultDto(
    VisitDetailDto Visit,
    int QueueNumber,
    bool AlreadyCheckedIn);

public sealed record PendingCheckInDto(
    int VisitId,
    string BookingCode,
    string PatientName,
    string PatientPhone,
    string DoctorName,
    string SpecialtyName,
    string ClinicRoom,
    DateTime Start,
    DateTime End,
    VisitStatus Status);

public sealed record OutboxMessageDto(
    int Id,
    int? VisitId,
    string Channel,
    string RecipientAddress,
    string Subject,
    string Body,
    string ReminderType,
    string Status,
    DateTime CreatedAtVietnam);

public sealed record ReminderRunResultDto(int RemindersSent24h, int RemindersSent2h)
{
    public int TotalSent => RemindersSent24h + RemindersSent2h;
}

public sealed record FamilyDependentDto(
    int Id,
    string Name,
    DateOnly? DateOfBirth,
    string Gender,
    string Phone,
    string Relationship,
    string Notes,
    int ActiveVisits);

public sealed record SaveDependentCommand(
    string Name,
    DateOnly? DateOfBirth,
    string Gender,
    string Phone,
    string Relationship,
    string Notes);

public sealed record BookablePatientOptionDto(int PatientId, string Name, string Label);

public sealed record SubmitFeedbackCommand(int VisitId, int Rating, string? Comment);

public sealed record SystemStatusDto(
    string Provider,
    int Specialties,
    int Doctors,
    int Patients,
    int Visits,
    int OutboxMessages,
    int Notifications,
    bool AllowDemoReset);

// ---- CareFlow v4 DTOs & Commands ----
public sealed record CompleteVisitCommand(
    int VisitId,
    string Diagnosis,
    string? DoctorAdvice,
    DateOnly? FollowUpDate);

public sealed record WalkInCheckInCommand(
    int? ExistingPatientId,
    string? NewPatientName,
    string? NewPatientPhone,
    string? NewPatientGender,
    int SpecialtyId,
    int? DoctorId,
    string? Reason);

// ---- CareFlow v5 Scheduling Assistant DTOs ----
public sealed record ChatTurnDto(string Role, string Content);

public sealed record ChatAssistantRequest(
    string Message,
    IReadOnlyList<ChatTurnDto>? History = null);

public sealed record AssistantSuggestedSlotDto(
    int DoctorId,
    int ShiftId,
    int SpecialtyId,
    string SpecialtyName,
    string DoctorName,
    string DoctorTitle,
    string ClinicRoom,
    DateTime Start,
    DateTime End,
    int MatchScore,
    string Reason,
    string QuickPickUrl);

public sealed record ChatAssistantReplyDto(
    string Reply,
    string Mode,
    bool GuardrailTriggered,
    IReadOnlyList<AssistantSuggestedSlotDto> SuggestedSlots,
    IReadOnlyList<string> QuickSuggestions);

public sealed record GeminiGenerateRequest(
    string SystemInstruction,
    string UserPrompt,
    IReadOnlyList<ChatTurnDto>? History = null);

public sealed record GeminiGenerateResponse(
    bool Success,
    string? Text = null,
    string? FailureReason = null);
