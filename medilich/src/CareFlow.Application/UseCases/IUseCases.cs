using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Domain;

namespace CareFlow.Application.UseCases;

public interface IScheduleUseCase
{
    Task<IReadOnlyList<Specialty>> GetSpecialtiesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Doctor>> GetActiveDoctorsAsync(int? specialtyId = null, CancellationToken ct = default);
    Task<SuggestionResult> SuggestSlotsAsync(SearchCriteria criteria, int fallbackDays = 7, int maxFallbackSlots = 3, CancellationToken ct = default);
    Task<IReadOnlyList<DayAvailabilityBadge>> GetDayStripAvailabilityAsync(int specialtyId, int? doctorId, DateOnly startDay, int daysCount = 7, DaySession session = DaySession.All, CancellationToken ct = default);
    Task<IReadOnlyList<SpecialtySummaryBadge>> GetSpecialtySummariesAsync(DateOnly day, DaySession session = DaySession.All, CancellationToken ct = default);
    Task<IReadOnlyList<PublicDoctorProfileDto>> GetPublicDoctorDirectoryAsync(int? specialtyId = null, string? q = null, CancellationToken ct = default);
}

public interface IBookingUseCase
{
    Task<AppResult<VisitDetailDto>> CreateBookingAsync(ActorContext actor, CreateBookingCommand cmd, CancellationToken ct = default);
    Task<AppResult<VisitDetailDto>> RescheduleBookingAsync(ActorContext actor, RescheduleBookingCommand cmd, CancellationToken ct = default);
    Task<AppResult> ConfirmBookingAsync(ActorContext actor, int visitId, string? expectedStamp = null, CancellationToken ct = default);
    Task<AppResult> CancelBookingAsync(ActorContext actor, int visitId, string? cancelReason, string? expectedStamp = null, CancellationToken ct = default);
    Task<AppResult> CheckInVisitAsync(ActorContext actor, int visitId, CancellationToken ct = default);
    Task<AppResult<BatchConfirmResultDto>> BatchConfirmDoctorVisitsAsync(ActorContext actor, DateOnly day, CancellationToken ct = default);
    Task<AppResult<PublicLookupResultDto>> PublicLookupAsync(string bookingCode, string phoneLast4, CancellationToken ct = default);

    Task<AppResult<VisitDetailDto>> GetVisitForActorAsync(ActorContext actor, int visitId, CancellationToken ct = default);
    Task<IReadOnlyList<VisitDetailDto>> GetPatientVisitsAsync(ActorContext actor, CancellationToken ct = default);
    Task<AppResult<DoctorScheduleOverviewDto>> GetDoctorScheduleAsync(ActorContext actor, DateOnly fromDay, DateOnly toDay, string statusFilter = "all", CancellationToken ct = default);
    Task<IReadOnlyList<VisitDetailDto>> GetAdminAppointmentsAsync(AppointmentFilterQuery query, CancellationToken ct = default);
}

public interface IAuthUseCase
{
    Task<AppResult<AuthenticatedUserDto>> AuthenticateAsync(string userName, string password, string? clientKey = null, CancellationToken ct = default);
    Task<AppResult<AuthenticatedUserDto>> RegisterPatientAsync(RegisterPatientCommand cmd, CancellationToken ct = default);
    Task<AppResult<UserProfileDto>> GetUserProfileAsync(ActorContext actor, CancellationToken ct = default);
    Task<AppResult<AuthenticatedUserDto>> UpdateOwnProfileAsync(ActorContext actor, UpdateOwnProfileCommand cmd, CancellationToken ct = default);
    Task<AppResult> ChangePasswordAsync(ActorContext actor, string currentPassword, string newPassword, CancellationToken ct = default);
}

public interface IClinicAdminUseCase
{
    Task<IReadOnlyList<SpecialtyDto>> GetSpecialtiesAsync(CancellationToken ct = default);
    Task<AppResult> CreateSpecialtyAsync(ActorContext actor, SaveSpecialtyCommand cmd, CancellationToken ct = default);
    Task<AppResult> UpdateSpecialtyAsync(ActorContext actor, int id, SaveSpecialtyCommand cmd, CancellationToken ct = default);
    Task<AppResult> DeleteSpecialtyAsync(ActorContext actor, int id, CancellationToken ct = default);

    Task<IReadOnlyList<DoctorDto>> GetDoctorsAsync(int? specialtyId = null, CancellationToken ct = default);
    Task<AppResult> CreateDoctorAsync(ActorContext actor, SaveDoctorCommand cmd, CancellationToken ct = default);
    Task<AppResult> UpdateDoctorAsync(ActorContext actor, int id, SaveDoctorCommand cmd, CancellationToken ct = default);

    Task<IReadOnlyList<PatientDto>> GetPatientsAsync(string? q = null, int maxTake = 200, CancellationToken ct = default);
    Task<AppResult<Patient360Dto>> GetPatient360Async(int patientId, CancellationToken ct = default);
    Task<AppResult> CreatePatientAsync(ActorContext actor, SavePatientCommand cmd, CancellationToken ct = default);
    Task<AppResult> UpdatePatientAsync(ActorContext actor, int id, SavePatientCommand cmd, CancellationToken ct = default);

    Task<IReadOnlyList<ShiftDetailDto>> GetShiftsAsync(int? doctorId, DateOnly fromDay, int maxTake = 150, CancellationToken ct = default);
    Task<AppResult> CreateShiftAsync(ActorContext actor, SaveShiftCommand cmd, CancellationToken ct = default);
    Task<AppResult<BulkShiftResult>> CreateBulkShiftsAsync(ActorContext actor, BulkShiftCommand cmd, CancellationToken ct = default);
    Task<AppResult> UpdateShiftAsync(ActorContext actor, int shiftId, SaveShiftCommand cmd, CancellationToken ct = default);
    Task<AppResult> DeleteShiftAsync(ActorContext actor, int shiftId, CancellationToken ct = default);

    Task<IReadOnlyList<AppUserDto>> GetUsersAsync(string roleFilter = "all", string? q = null, CancellationToken ct = default);
    Task<AppResult> ToggleUserEnabledAsync(ActorContext actor, int userId, CancellationToken ct = default);
    Task<AppResult> ResetUserPasswordAsync(ActorContext actor, int userId, string newPassword, CancellationToken ct = default);
}

public interface IAnalyticsUseCase
{
    Task<DashboardAnalyticsDto> GetDashboardAsync(DateOnly fromDay, DateOnly toDay, int? specialtyId = null, CancellationToken ct = default);
    Task<byte[]> ExportVisitsCsvAsync(DateOnly fromDay, DateOnly toDay, int? specialtyId = null, CancellationToken ct = default);
}

public interface IAuditLogUseCase
{
    Task<IReadOnlyList<AuditLogDto>> GetRecentLogsAsync(int take = 80, string? entityType = null, string? q = null, CancellationToken ct = default);
}

public interface INotificationUseCase
{
    Task<IReadOnlyList<NotificationDto>> GetForUserAsync(ActorContext actor, int take = 25, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(ActorContext actor, CancellationToken ct = default);
    Task<AppResult> MarkAsReadAsync(ActorContext actor, int notificationId, CancellationToken ct = default);
    Task<AppResult> MarkAllAsReadAsync(ActorContext actor, CancellationToken ct = default);
    Task CreateAndPublishAsync(int userId, string title, string body, string? linkUrl, string category, CancellationToken ct = default);
}

public interface IWaitlistUseCase
{
    Task<AppResult<WaitlistEntryDto>> JoinAsync(ActorContext actor, JoinWaitlistCommand cmd, CancellationToken ct = default);
    Task<IReadOnlyList<WaitlistEntryDto>> GetMineAsync(ActorContext actor, CancellationToken ct = default);
    Task<AppResult> CancelAsync(ActorContext actor, int waitlistId, CancellationToken ct = default);
    Task<int> NotifyMatchingWaitersAsync(int specialtyId, int doctorId, string doctorName, DateTime freedSlotStart, CancellationToken ct = default);
}

public interface IBlockoutUseCase
{
    Task<IReadOnlyList<DoctorBlockoutDto>> GetBlockoutsAsync(int? doctorId, DateOnly fromDay, CancellationToken ct = default);
    Task<AppResult> CreateBlockoutAsync(ActorContext actor, CreateBlockoutCommand cmd, CancellationToken ct = default);
    Task<AppResult> DeleteBlockoutAsync(ActorContext actor, int blockoutId, CancellationToken ct = default);
}

public interface IQuickSearchUseCase
{
    Task<IReadOnlyList<QuickSearchItemDto>> SearchAsync(ActorContext actor, string query, CancellationToken ct = default);
}

public interface IQueueUseCase
{
    Task<AppResult<CheckInTicketResultDto>> CheckInByCodeAsync(ActorContext actor, string rawCodeOrQr, CancellationToken ct = default);
    Task<IReadOnlyList<RoomQueueBoardDto>> GetLiveQueueBoardAsync(DateOnly? day = null, CancellationToken ct = default);
    Task<IReadOnlyList<PendingCheckInDto>> GetTodayPendingCheckInsAsync(DateOnly? day = null, CancellationToken ct = default);
    Task<AppResult<VisitDetailDto>> CallPatientIntoRoomAsync(ActorContext actor, int visitId, CancellationToken ct = default);
    Task<AppResult<VisitDetailDto>> CompleteVisitAsync(ActorContext actor, CompleteVisitCommand cmd, CancellationToken ct = default);
    Task<AppResult<VisitDetailDto>> UpdateClinicalSummaryAsync(ActorContext actor, CompleteVisitCommand cmd, CancellationToken ct = default);
    Task<AppResult> MarkNoShowAsync(ActorContext actor, int visitId, string? note = null, CancellationToken ct = default);
    Task<AppResult<CheckInTicketResultDto>> WalkInFastCheckInAsync(ActorContext actor, WalkInCheckInCommand cmd, CancellationToken ct = default);
}

public interface IOutboxUseCase
{
    Task<IReadOnlyList<OutboxMessageDto>> GetMessagesAsync(string channel = "all", int take = 100, CancellationToken ct = default);
    Task<ReminderRunResultDto> RunDueRemindersAsync(CancellationToken ct = default);
}

public interface IFamilyUseCase
{
    Task<IReadOnlyList<FamilyDependentDto>> GetDependentsAsync(ActorContext actor, CancellationToken ct = default);
    Task<IReadOnlyList<BookablePatientOptionDto>> GetBookablePatientsAsync(ActorContext actor, CancellationToken ct = default);
    Task<AppResult<FamilyDependentDto>> CreateDependentAsync(ActorContext actor, SaveDependentCommand cmd, CancellationToken ct = default);
    Task<AppResult> UpdateDependentAsync(ActorContext actor, int dependentPatientId, SaveDependentCommand cmd, CancellationToken ct = default);
    Task<AppResult> DeleteDependentAsync(ActorContext actor, int dependentPatientId, CancellationToken ct = default);
}

public interface IFeedbackUseCase
{
    Task<AppResult> SubmitFeedbackAsync(ActorContext actor, SubmitFeedbackCommand cmd, CancellationToken ct = default);
}

public interface ISystemToolsUseCase
{
    Task<SystemStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task<AppResult<(byte[] Bytes, string FileName)>> CreateSqliteBackupAsync(ActorContext actor, CancellationToken ct = default);
    Task<AppResult> ResetDemoDataAsync(ActorContext actor, CancellationToken ct = default);
    Task<AppResult> ClearOperationalDataAsync(ActorContext actor, CancellationToken ct = default);
}

public interface IGeminiTextClient
{
    bool IsConfigured { get; }
    Task<GeminiGenerateResponse> GenerateTextAsync(GeminiGenerateRequest request, CancellationToken ct = default);
}

public interface IChatAssistantUseCase
{
    Task<AppResult<ChatAssistantReplyDto>> AskAsync(
        ActorContext? actor,
        ChatAssistantRequest request,
        string? clientKey = null,
        CancellationToken ct = default);
}
