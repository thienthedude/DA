using System.Data;
using System.Globalization;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.Realtime;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Concurrency;
using CareFlow.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.UseCases;

public sealed class QueueUseCase(
    CareFlowDbContext db,
    KeyedAsyncLock keyedLock,
    IRealtimeNotifier realtime,
    TimeProvider clock) : IQueueUseCase
{
    public async Task<AppResult<CheckInTicketResultDto>> CheckInByCodeAsync(
        ActorContext actor,
        string rawCodeOrQr,
        CancellationToken ct = default)
    {
        if (actor.Role == UserRole.Patient)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Forbidden, "Bệnh nhân không có quyền thực hiện tiếp đón tại quầy.");

        var code = TicketQrParser.ExtractBookingCode(rawCodeOrQr);
        if (code is null)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Validation, "Mã phiếu hẹn hoặc chuỗi QR không đúng định dạng (CF-...).");

        var meta = await db.Visits.AsNoTracking()
            .Include(v => v.Shift)
            .Include(v => v.Doctor)
            .Where(v => v.BookingCode.ToUpper() == code)
            .Select(v => new
            {
                v.Id,
                v.DoctorId,
                Day = DateOnly.FromDateTime(v.Start),
                Room = string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom
            })
            .FirstOrDefaultAsync(ct);

        if (meta is null)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.NotFound, $"Không tìm thấy lịch hẹn mang mã {code}.");

        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được tiếp đón lịch hẹn thuộc mình phụ trách.");

        using var _ = await keyedLock.AcquireAsync([$"queue:{meta.Room}:{meta.Day:yyyyMMdd}"], ct);

        var visit = await db.Visits
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .FirstOrDefaultAsync(v => v.Id == meta.Id, ct);

        if (visit is null)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (visit.Status == VisitStatus.Cancelled)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.PolicyViolation, "Phiếu hẹn này đã bị hủy, không thể tiếp đón.");
        if (visit.Status == VisitStatus.Completed)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.PolicyViolation, "Ca khám này đã hoàn tất, không thể tiếp đón lại.");
        if (visit.Status == VisitStatus.NoShow)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.PolicyViolation, "Lịch hẹn này đã được ghi nhận vắng mặt, không thể tiếp đón.");

        bool alreadyCheckedIn = visit.CheckedInAtUtc.HasValue && visit.QueueNumber.HasValue;
        var utcNow = clock.GetUtcNow();

        if (!alreadyCheckedIn)
        {
            var dayStart = meta.Day.ToDateTime(TimeOnly.MinValue);
            var dayEnd = meta.Day.AddDays(1).ToDateTime(TimeOnly.MinValue);

            var existingNumbers = await db.Visits.AsNoTracking()
                .Where(v => v.DoctorId == visit.DoctorId && v.Start >= dayStart && v.Start < dayEnd && v.QueueNumber != null)
                .Select(v => v.QueueNumber!.Value)
                .ToListAsync(ct);

            visit.QueueNumber = QueueEngine.ComputeNextQueueNumber(existingNumbers);
            if (visit.Status == VisitStatus.Pending) visit.Status = VisitStatus.Confirmed;
            visit.CheckedInAtUtc ??= utcNow.UtcDateTime;
            visit.UpdatedAtUtc = utcNow.UtcDateTime;
            visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = utcNow.UtcDateTime,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = actor.Role.ToString(),
                Action = "BOOK_CHECKED_IN",
                EntityType = "Visit",
                EntityRef = visit.BookingCode,
                Summary = $"Tiếp đón QR {visit.BookingCode} · Số thứ tự #{visit.QueueNumber:00} · Phòng {meta.Room}"
            });

            await db.SaveChangesAsync(ct);

            var vnNow = BookingPolicy.ToVietnamNow(utcNow);
            await realtime.PublishQueueChangedAsync(new QueueChangedEvent(
                meta.Room, visit.Doctor.Name, visit.BookingCode, visit.QueueNumber.Value,
                QueueEngine.MaskPatientName(visit.Patient.Name), vnNow, "CHECKED_IN"), ct);

            await realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
                "BOOK_CHECKED_IN", visit.DoctorId, meta.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                visit.BookingCode, actor.FullName, actor.Role.ToString(),
                $"Tiếp đón {visit.BookingCode} · STT #{visit.QueueNumber:00} ({meta.Room})",
                vnNow, utcNow.ToUnixTimeMilliseconds()), ct);
        }

        var dto = MapVisit(visit, meta.Room);
        return AppResult<CheckInTicketResultDto>.Ok(new CheckInTicketResultDto(dto, visit.QueueNumber ?? 1, alreadyCheckedIn));
    }

    public async Task<IReadOnlyList<RoomQueueBoardDto>> GetLiveQueueBoardAsync(DateOnly? day = null, CancellationToken ct = default)
    {
        var targetDay = day ?? DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var dayStart = targetDay.ToDateTime(TimeOnly.MinValue);
        var dayEnd = targetDay.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var checkedInVisits = await db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .Where(v => v.Start >= dayStart && v.Start < dayEnd &&
                        (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
                        v.CheckedInAtUtc != null)
            .OrderBy(v => v.QueueNumber ?? int.MaxValue)
            .ThenBy(v => v.CheckedInAtUtc)
            .ToListAsync(ct);

        var activeRooms = await db.Shifts.AsNoTracking()
            .Include(s => s.Doctor).ThenInclude(d => d.Specialty)
            .Where(s => s.Start >= dayStart && s.Start < dayEnd && s.Doctor.IsActive)
            .ToListAsync(ct);

        var roomMeta = activeRooms
            .GroupBy(s => string.IsNullOrWhiteSpace(s.ClinicRoom) ? s.Doctor.ClinicRoom : s.ClinicRoom, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (DoctorName: g.First().Doctor.Name, SpecialtyName: g.First().Doctor.Specialty.Name, g.First().DurationMinutes), StringComparer.OrdinalIgnoreCase);

        foreach (var v in checkedInVisits)
        {
            var r = string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom;
            roomMeta.TryAdd(r, (v.Doctor.Name, v.Doctor.Specialty.Name, v.Shift.DurationMinutes));
        }

        var byRoom = checkedInVisits.ToLookup(v => string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom, StringComparer.OrdinalIgnoreCase);
        var boards = new List<RoomQueueBoardDto>(roomMeta.Count);

        foreach (var kv in roomMeta.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var roomVisits = byRoom[kv.Key].ToList();
            var inProgress = roomVisits
                .Where(v => v.Status == VisitStatus.InProgress)
                .OrderBy(v => v.StartedAtUtc ?? v.CheckedInAtUtc)
                .FirstOrDefault();

            QueueEntryDto? currentServing = null;
            bool isServingActive = false;
            var waitingList = new List<QueueEntryDto>();

            if (inProgress is not null)
            {
                isServingActive = true;
                currentServing = new QueueEntryDto(
                    inProgress.Id,
                    inProgress.BookingCode,
                    inProgress.QueueNumber ?? 1,
                    kv.Key,
                    inProgress.Doctor.Name,
                    inProgress.Doctor.Specialty.Name,
                    QueueEngine.MaskPatientName(inProgress.Patient.Name),
                    inProgress.Start,
                    BookingPolicy.ToVietnamTime(inProgress.CheckedInAtUtc!.Value),
                    0,
                    IsInProgress: true,
                    StartedAtVietnam: inProgress.StartedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(inProgress.StartedAtUtc.Value) : null);

                var waitingVisits = roomVisits
                    .Where(v => v.Id != inProgress.Id && v.Status is VisitStatus.Pending or VisitStatus.Confirmed)
                    .OrderBy(v => v.QueueNumber ?? int.MaxValue)
                    .ThenBy(v => v.CheckedInAtUtc)
                    .ToList();

                for (int idx = 0; idx < waitingVisits.Count; idx++)
                {
                    var v = waitingVisits[idx];
                    waitingList.Add(new QueueEntryDto(
                        v.Id,
                        v.BookingCode,
                        v.QueueNumber ?? (idx + 2),
                        kv.Key,
                        v.Doctor.Name,
                        v.Doctor.Specialty.Name,
                        QueueEngine.MaskPatientName(v.Patient.Name),
                        v.Start,
                        BookingPolicy.ToVietnamTime(v.CheckedInAtUtc!.Value),
                        QueueEngine.EstimateWaitMinutes(idx + 1, kv.Value.DurationMinutes),
                        IsInProgress: false,
                        StartedAtVietnam: null));
                }
            }
            else
            {
                var orderedWaiting = roomVisits
                    .Where(v => v.Status is VisitStatus.Pending or VisitStatus.Confirmed)
                    .OrderBy(v => v.QueueNumber ?? int.MaxValue)
                    .ThenBy(v => v.CheckedInAtUtc)
                    .ToList();

                if (orderedWaiting.Count > 0)
                {
                    var first = orderedWaiting[0];
                    currentServing = new QueueEntryDto(
                        first.Id,
                        first.BookingCode,
                        first.QueueNumber ?? 1,
                        kv.Key,
                        first.Doctor.Name,
                        first.Doctor.Specialty.Name,
                        QueueEngine.MaskPatientName(first.Patient.Name),
                        first.Start,
                        BookingPolicy.ToVietnamTime(first.CheckedInAtUtc!.Value),
                        0,
                        IsInProgress: false,
                        StartedAtVietnam: null);

                    for (int idx = 0; idx < orderedWaiting.Count - 1; idx++)
                    {
                        var v = orderedWaiting[idx + 1];
                        waitingList.Add(new QueueEntryDto(
                            v.Id,
                            v.BookingCode,
                            v.QueueNumber ?? (idx + 2),
                            kv.Key,
                            v.Doctor.Name,
                            v.Doctor.Specialty.Name,
                            QueueEngine.MaskPatientName(v.Patient.Name),
                            v.Start,
                            BookingPolicy.ToVietnamTime(v.CheckedInAtUtc!.Value),
                            QueueEngine.EstimateWaitMinutes(idx + 1, kv.Value.DurationMinutes),
                            IsInProgress: false,
                            StartedAtVietnam: null));
                    }
                }
            }

            boards.Add(new RoomQueueBoardDto(
                kv.Key, kv.Value.DoctorName, kv.Value.SpecialtyName,
                currentServing,
                waitingList.ToArray(),
                isServingActive));
        }

        return boards
            .OrderByDescending(b => b.IsServingActive)
            .ThenByDescending(b => b.CurrentServing is not null)
            .ThenBy(b => b.ClinicRoom, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyList<PendingCheckInDto>> GetTodayPendingCheckInsAsync(DateOnly? day = null, CancellationToken ct = default)
    {
        var targetDay = day ?? DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        var dayStart = targetDay.ToDateTime(TimeOnly.MinValue);
        var dayEnd = targetDay.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var visits = await db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .Where(v => v.Start >= dayStart && v.Start < dayEnd &&
                        (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed) &&
                        v.CheckedInAtUtc == null)
            .OrderBy(v => v.Start)
            .ThenBy(v => v.Id)
            .ToListAsync(ct);

        return visits.Select(v => new PendingCheckInDto(
            v.Id,
            v.BookingCode,
            v.Patient.Name,
            v.Patient.Phone,
            v.Doctor.Name,
            v.Doctor.Specialty.Name,
            string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom,
            v.Start,
            v.End,
            v.Status)).ToArray();
    }

    public async Task<AppResult<VisitDetailDto>> CallPatientIntoRoomAsync(ActorContext actor, int visitId, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Doctor or UserRole.Admin))
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Chỉ bác sĩ hoặc quản trị viên mới có quyền gọi bệnh nhân vào phòng khám.");

        var meta = await db.Visits.AsNoTracking()
            .Include(v => v.Shift)
            .Include(v => v.Doctor)
            .Where(v => v.Id == visitId)
            .Select(v => new
            {
                v.Id,
                v.DoctorId,
                Day = DateOnly.FromDateTime(v.Start),
                Room = string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom
            })
            .FirstOrDefaultAsync(ct);

        if (meta is null)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được gọi bệnh nhân thuộc lịch khám của mình.");

        using var _ = await keyedLock.AcquireAsync([$"queue:{meta.Room}:{meta.Day:yyyyMMdd}"], ct);

        var visit = await db.Visits
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .FirstOrDefaultAsync(v => v.Id == visitId, ct);

        if (visit is null)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");

        var dayStart = meta.Day.ToDateTime(TimeOnly.MinValue);
        var dayEnd = meta.Day.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var inProgressToday = await db.Visits.AsNoTracking()
            .Where(v => v.Id != visit.Id &&
                        v.Status == VisitStatus.InProgress &&
                        v.Start >= dayStart && v.Start < dayEnd)
            .Select(v => new
            {
                v.DoctorId,
                ShiftRoom = v.Shift.ClinicRoom,
                DoctorRoom = v.Doctor.ClinicRoom
            })
            .ToListAsync(ct);

        bool hasOtherInProgress = inProgressToday.Any(v =>
            v.DoctorId == visit.DoctorId ||
            string.Equals(string.IsNullOrWhiteSpace(v.ShiftRoom) ? v.DoctorRoom : v.ShiftRoom, meta.Room, StringComparison.OrdinalIgnoreCase));

        var policy = BookingPolicy.CanCallIntoRoom(actor.Role, visit.Status, visit.CheckedInAtUtc.HasValue, hasOtherInProgress);
        if (!policy.Allowed)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);

        var utcNow = clock.GetUtcNow();
        var vnNow = BookingPolicy.ToVietnamNow(utcNow);

        visit.Status = VisitStatus.InProgress;
        visit.StartedAtUtc = utcNow.UtcDateTime;
        visit.UpdatedAtUtc = utcNow.UtcDateTime;
        visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow.UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "VISIT_CALLED_IN",
            EntityType = "Visit",
            EntityRef = visit.BookingCode,
            Summary = $"Gọi bệnh nhân {visit.Patient.Name} (STT #{visit.QueueNumber ?? 0:00}) vào phòng {meta.Room}"
        });

        var recipientUserId = await ResolvePatientRecipientUserIdAsync(visit.PatientId, visit.Patient.GuardianUserId, ct);
        NotificationEntity? notif = null;
        if (recipientUserId.HasValue)
        {
            var qLabel = visit.QueueNumber.HasValue ? $"STT #{visit.QueueNumber.Value:00}" : "Lượt khám của bạn";
            var doctorLabel = FormatDoctorLabel(visit.Doctor.Name);
            notif = new NotificationEntity
            {
                UserId = recipientUserId.Value,
                Title = "Mời vào phòng khám",
                Body = $"{qLabel} — Mời bạn vào Phòng {meta.Room} gặp {doctorLabel}",
                LinkUrl = $"/Appointments/Ticket/{visit.Id}",
                Category = "success",
                IsRead = false,
                CreatedAtUtc = utcNow.UtcDateTime
            };
            db.Notifications.Add(notif);
        }

        await db.SaveChangesAsync(ct);

        if (notif is not null)
        {
            await realtime.PublishUserNotificationAsync(new UserNotificationEvent(
                notif.Id, notif.UserId, notif.Title, notif.Body, notif.LinkUrl, notif.Category, vnNow), ct);
        }

        await realtime.PublishQueueChangedAsync(new QueueChangedEvent(
            meta.Room, visit.Doctor.Name, visit.BookingCode, visit.QueueNumber ?? 0,
            QueueEngine.MaskPatientName(visit.Patient.Name), vnNow, "CALLED_IN"), ct);

        await realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
            "VISIT_CALLED_IN", visit.DoctorId, meta.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            visit.BookingCode, actor.FullName, actor.Role.ToString(),
            $"Mời bệnh nhân STT #{visit.QueueNumber ?? 0:00} vào phòng {meta.Room}",
            vnNow, utcNow.ToUnixTimeMilliseconds()), ct);

        return AppResult<VisitDetailDto>.Ok(MapVisit(visit, meta.Room));
    }

    public async Task<AppResult<VisitDetailDto>> CompleteVisitAsync(ActorContext actor, CompleteVisitCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Doctor or UserRole.Admin))
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Chỉ bác sĩ hoặc quản trị viên mới có quyền hoàn tất ca khám.");

        var diagnosis = (cmd.Diagnosis ?? "").Trim();
        if (string.IsNullOrWhiteSpace(diagnosis))
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Vui lòng nhập chẩn đoán trước khi hoàn tất ca khám.");
        if (diagnosis.Length > 1000)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Nội dung chẩn đoán không được vượt quá 1000 ký tự.");

        var advice = string.IsNullOrWhiteSpace(cmd.DoctorAdvice) ? null : cmd.DoctorAdvice.Trim();
        if (advice is not null && advice.Length > 2000)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Lời dặn của bác sĩ không được vượt quá 2000 ký tự.");

        var meta = await db.Visits.AsNoTracking()
            .Include(v => v.Shift)
            .Include(v => v.Doctor)
            .Where(v => v.Id == cmd.VisitId)
            .Select(v => new
            {
                v.Id,
                v.DoctorId,
                Day = DateOnly.FromDateTime(v.Start),
                Room = string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom
            })
            .FirstOrDefaultAsync(ct);

        if (meta is null)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được hoàn tất ca khám thuộc mình phụ trách.");

        using var _ = await keyedLock.AcquireAsync([$"queue:{meta.Room}:{meta.Day:yyyyMMdd}"], ct);

        var visit = await db.Visits
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .FirstOrDefaultAsync(v => v.Id == cmd.VisitId, ct);

        if (visit is null)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");

        var policy = BookingPolicy.CanCompleteVisit(actor.Role, visit.Status, visit.CheckedInAtUtc.HasValue);
        if (!policy.Allowed)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);

        var utcNow = clock.GetUtcNow();
        var vnNow = BookingPolicy.ToVietnamNow(utcNow);

        visit.Status = VisitStatus.Completed;
        visit.StartedAtUtc ??= utcNow.UtcDateTime;
        visit.CompletedAtUtc = utcNow.UtcDateTime;
        visit.Diagnosis = diagnosis;
        visit.DoctorAdvice = advice;
        visit.FollowUpDate = cmd.FollowUpDate;
        visit.UpdatedAtUtc = utcNow.UtcDateTime;
        visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow.UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "VISIT_COMPLETED",
            EntityType = "Visit",
            EntityRef = visit.BookingCode,
            Summary = $"Hoàn tất ca khám {visit.BookingCode} cho {visit.Patient.Name} ({visit.Doctor.Name})"
        });

        var recipientUserId = await ResolvePatientRecipientUserIdAsync(visit.PatientId, visit.Patient.GuardianUserId, ct);
        NotificationEntity? notif = null;
        if (recipientUserId.HasValue)
        {
            var doctorLabel = FormatDoctorLabel(visit.Doctor.Name);
            notif = new NotificationEntity
            {
                UserId = recipientUserId.Value,
                Title = "Phiếu kết quả khám đã sẵn sàng",
                Body = $"{doctorLabel} đã hoàn tất buổi khám và cập nhật lời dặn. Bấm để xem phiếu kết quả.",
                LinkUrl = $"/Appointments/Summary/{visit.Id}",
                Category = "success",
                IsRead = false,
                CreatedAtUtc = utcNow.UtcDateTime
            };
            db.Notifications.Add(notif);
        }

        await db.SaveChangesAsync(ct);

        if (notif is not null)
        {
            await realtime.PublishUserNotificationAsync(new UserNotificationEvent(
                notif.Id, notif.UserId, notif.Title, notif.Body, notif.LinkUrl, notif.Category, vnNow), ct);
        }

        await realtime.PublishQueueChangedAsync(new QueueChangedEvent(
            meta.Room, visit.Doctor.Name, visit.BookingCode, visit.QueueNumber ?? 0,
            QueueEngine.MaskPatientName(visit.Patient.Name), vnNow, "COMPLETED"), ct);

        await realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
            "VISIT_COMPLETED", visit.DoctorId, meta.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            visit.BookingCode, actor.FullName, actor.Role.ToString(),
            $"Hoàn tất ca khám {visit.BookingCode} ({meta.Room})",
            vnNow, utcNow.ToUnixTimeMilliseconds()), ct);

        return AppResult<VisitDetailDto>.Ok(MapVisit(visit, meta.Room));
    }

    public async Task<AppResult<VisitDetailDto>> UpdateClinicalSummaryAsync(ActorContext actor, CompleteVisitCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Doctor or UserRole.Admin))
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Chỉ bác sĩ hoặc quản trị viên mới có quyền cập nhật kết quả khám.");

        var diagnosis = (cmd.Diagnosis ?? "").Trim();
        if (string.IsNullOrWhiteSpace(diagnosis))
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Vui lòng nhập nội dung chẩn đoán.");
        if (diagnosis.Length > 1000)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Nội dung chẩn đoán không được vượt quá 1000 ký tự.");

        var advice = string.IsNullOrWhiteSpace(cmd.DoctorAdvice) ? null : cmd.DoctorAdvice.Trim();
        if (advice is not null && advice.Length > 2000)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Lời dặn của bác sĩ không được vượt quá 2000 ký tự.");

        var visit = await db.Visits
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .FirstOrDefaultAsync(v => v.Id == cmd.VisitId, ct);

        if (visit is null)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Doctor && visit.DoctorId != actor.DoctorId)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được cập nhật kết quả cho lịch khám thuộc mình phụ trách.");

        var policy = BookingPolicy.CanEditClinicalSummary(actor.Role, visit.Status);
        if (!policy.Allowed)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);

        var utcNow = clock.GetUtcNow().UtcDateTime;
        visit.Diagnosis = diagnosis;
        visit.DoctorAdvice = advice;
        visit.FollowUpDate = cmd.FollowUpDate;
        visit.UpdatedAtUtc = utcNow;
        visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "VISIT_SUMMARY_UPDATED",
            EntityType = "Visit",
            EntityRef = visit.BookingCode,
            Summary = $"Cập nhật kết quả khám {visit.BookingCode} cho {visit.Patient.Name}"
        });

        await db.SaveChangesAsync(ct);
        return AppResult<VisitDetailDto>.Ok(MapVisit(visit));
    }

    public async Task<AppResult> MarkNoShowAsync(ActorContext actor, int visitId, string? note = null, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Doctor or UserRole.Admin or UserRole.Receptionist))
            return AppResult.Fail(AppErrorCode.Forbidden, "Bạn không có quyền ghi nhận bệnh nhân vắng mặt.");

        var meta = await db.Visits.AsNoTracking()
            .Include(v => v.Shift)
            .Include(v => v.Doctor)
            .Where(v => v.Id == visitId)
            .Select(v => new
            {
                v.Id,
                v.DoctorId,
                Day = DateOnly.FromDateTime(v.Start),
                Room = string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom
            })
            .FirstOrDefaultAsync(ct);

        if (meta is null)
            return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được ghi nhận vắng mặt cho lịch khám thuộc mình phụ trách.");

        using var _ = await keyedLock.AcquireAsync([$"queue:{meta.Room}:{meta.Day:yyyyMMdd}"], ct);

        var visit = await db.Visits
            .Include(v => v.Patient)
            .Include(v => v.Doctor)
            .FirstOrDefaultAsync(v => v.Id == visitId, ct);

        if (visit is null)
            return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");

        var policy = BookingPolicy.CanMarkNoShow(actor.Role, visit.Status);
        if (!policy.Allowed)
            return AppResult.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);

        var utcNow = clock.GetUtcNow();
        var vnNow = BookingPolicy.ToVietnamNow(utcNow);
        var reason = string.IsNullOrWhiteSpace(note) ? "Bệnh nhân không đến khám" : note.Trim();
        if (reason.Length > 400) reason = reason[..400];

        bool wasCheckedIn = visit.CheckedInAtUtc.HasValue;
        visit.Status = VisitStatus.NoShow;
        visit.CancelReason = reason;
        visit.UpdatedAtUtc = utcNow.UtcDateTime;
        visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow.UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "VISIT_NO_SHOW",
            EntityType = "Visit",
            EntityRef = visit.BookingCode,
            Summary = $"Ghi nhận vắng mặt {visit.BookingCode} ({visit.Patient.Name}) — {reason}"
        });

        await db.SaveChangesAsync(ct);

        if (wasCheckedIn)
        {
            await realtime.PublishQueueChangedAsync(new QueueChangedEvent(
                meta.Room, visit.Doctor.Name, visit.BookingCode, visit.QueueNumber ?? 0,
                QueueEngine.MaskPatientName(visit.Patient.Name), vnNow, "NO_SHOW"), ct);
        }

        await realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
            "VISIT_NO_SHOW", visit.DoctorId, meta.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            visit.BookingCode, actor.FullName, actor.Role.ToString(),
            $"Ghi nhận bệnh nhân vắng mặt cho lịch {visit.BookingCode}",
            vnNow, utcNow.ToUnixTimeMilliseconds()), ct);

        return AppResult.Ok(visit.Id);
    }

    public async Task<AppResult<CheckInTicketResultDto>> WalkInFastCheckInAsync(ActorContext actor, WalkInCheckInCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role == UserRole.Patient)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Forbidden, "Bệnh nhân không có quyền tiếp nhận khám trực tiếp tại quầy.");

        int? targetDoctorId = cmd.DoctorId is > 0 ? cmd.DoctorId : null;
        if (actor.Role == UserRole.Doctor)
        {
            if (actor.DoctorId is null)
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Forbidden, "Tài khoản bác sĩ không hợp lệ.");
            if (targetDoctorId.HasValue && targetDoctorId.Value != actor.DoctorId.Value)
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được tiếp nhận khách vãng lai cho lịch khám của chính mình.");
            targetDoctorId = actor.DoctorId.Value;
        }

        if (cmd.SpecialtyId <= 0)
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Validation, "Vui lòng chọn chuyên khoa tiếp nhận.");

        bool useExistingPatient = cmd.ExistingPatientId is > 0;
        var newName = (cmd.NewPatientName ?? "").Trim();
        var newPhone = (cmd.NewPatientPhone ?? "").Trim();
        var newGender = string.IsNullOrWhiteSpace(cmd.NewPatientGender) ? "Khác" : cmd.NewPatientGender.Trim();

        if (useExistingPatient)
        {
            bool exists = await db.Patients.AsNoTracking().AnyAsync(p => p.Id == cmd.ExistingPatientId!.Value, ct);
            if (!exists)
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy hồ sơ bệnh nhân đã chọn.");
        }
        else
        {
            if (newName.Length < 2)
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Validation, "Họ tên bệnh nhân phải có ít nhất 2 ký tự.");
            if (newPhone.Length < 8)
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Validation, "Số điện thoại bệnh nhân phải có ít nhất 8 ký tự.");
        }

        var utcNow = clock.GetUtcNow();
        var vnNow = BookingPolicy.ToVietnamNow(utcNow);
        var today = DateOnly.FromDateTime(vnNow);
        var dayStart = today.ToDateTime(TimeOnly.MinValue);
        var dayEnd = today.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var doctorQuery = db.Doctors.AsNoTracking()
            .Include(d => d.Specialty)
            .Where(d => d.IsActive && d.SpecialtyId == cmd.SpecialtyId);
        if (targetDoctorId.HasValue)
            doctorQuery = doctorQuery.Where(d => d.Id == targetDoctorId.Value);

        var docEntities = await doctorQuery.OrderBy(d => d.Id).ToListAsync(ct);
        if (docEntities.Count == 0)
        {
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Validation,
                "Hôm nay chuyên khoa này không còn khung giờ trống để tiếp nhận khách vãng lai. Vui lòng mở thêm ca làm việc hoặc đặt lịch vào ngày mai.");
        }

        var docIds = docEntities.Select(d => d.Id).ToArray();
        var shiftEntities = await db.Shifts.AsNoTracking()
            .Where(s => docIds.Contains(s.DoctorId) && s.Start >= dayStart && s.Start < dayEnd)
            .ToListAsync(ct);

        var activeVisits = await db.Visits.AsNoTracking()
            .Where(v => docIds.Contains(v.DoctorId) &&
                        v.Start >= dayStart && v.Start < dayEnd &&
                        (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress))
            .ToListAsync(ct);

        var blockouts = await db.DoctorBlockouts.AsNoTracking()
            .Where(b => docIds.Contains(b.DoctorId) && b.End > dayStart && b.Start < dayEnd)
            .ToListAsync(ct);

        var criteria = new SearchCriteria(
            cmd.SpecialtyId,
            targetDoctorId,
            today,
            TimeOnly.FromDateTime(vnNow),
            DaySession.All,
            SchedulingMode.Earliest);

        var candidates = SlotRanker.Suggest(
            criteria,
            docEntities.Select(d => d.ToDomain()).ToArray(),
            shiftEntities.Select(s => s.ToDomain()).ToArray(),
            activeVisits.Select(v => v.ToDomain()).ToArray(),
            vnNow.AddMinutes(-15),
            blockouts.Select(b => b.ToDomain()).ToArray());

        Slot? slot = candidates.FirstOrDefault();
        if (useExistingPatient && candidates.Count > 0)
        {
            var patVisitsToday = await db.Visits.AsNoTracking()
                .Where(v => v.PatientId == cmd.ExistingPatientId!.Value &&
                            v.Start >= dayStart && v.Start < dayEnd &&
                            (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress))
                .Select(v => new { v.Start, v.End })
                .ToListAsync(ct);

            slot = candidates.FirstOrDefault(c => !patVisitsToday.Any(pv => BookingPolicy.HasOverlap(pv.Start, pv.End, c.Start, c.End)));
        }

        if (slot is null)
        {
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Validation,
                "Hôm nay chuyên khoa này không còn khung giờ trống để tiếp nhận khách vãng lai. Vui lòng mở thêm ca làm việc hoặc đặt lịch vào ngày mai.");
        }

        var room = !string.IsNullOrWhiteSpace(slot.ClinicRoom)
            ? slot.ClinicRoom
            : docEntities.First(d => d.Id == slot.DoctorId).ClinicRoom;

        var lockKeys = new[]
        {
            $"doctor:{slot.DoctorId}",
            $"doctor:{slot.DoctorId}:{today:yyyyMMdd}",
            $"queue:{room}:{today:yyyyMMdd}"
        };
        Array.Sort(lockKeys, StringComparer.Ordinal);

        using var _ = await keyedLock.AcquireAsync(lockKeys, ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        try
        {
            if (db.Database.IsSqlServer())
            {
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT Id FROM careflow.Doctor WITH (UPDLOCK, HOLDLOCK) WHERE Id = {slot.DoctorId}", ct);
            }

            bool doctorConflict = await db.Visits.AnyAsync(v =>
                v.DoctorId == slot.DoctorId &&
                (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
                v.Start < slot.End && v.End > slot.Start, ct);

            if (doctorConflict)
            {
                await tx.RollbackAsync(ct);
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Conflict, "Khung giờ vừa được đặt bởi người khác. Vui lòng thao tác tiếp nhận lại.");
            }

            bool doctorBlocked = await db.DoctorBlockouts.AnyAsync(b =>
                b.DoctorId == slot.DoctorId && b.Start < slot.End && b.End > slot.Start, ct);
            if (doctorBlocked)
            {
                await tx.RollbackAsync(ct);
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Conflict, "Khung giờ này vừa được bác sĩ chặn nghỉ. Vui lòng thử lại.");
            }

            PatientEntity patient;
            if (useExistingPatient)
            {
                var found = await db.Patients.FirstOrDefaultAsync(p => p.Id == cmd.ExistingPatientId!.Value, ct);
                if (found is null)
                {
                    await tx.RollbackAsync(ct);
                    return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy hồ sơ bệnh nhân đã chọn.");
                }

                bool patientConflict = await db.Visits.AnyAsync(v =>
                    v.PatientId == found.Id &&
                    (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
                    v.Start < slot.End && v.End > slot.Start, ct);
                if (patientConflict)
                {
                    await tx.RollbackAsync(ct);
                    return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Conflict, "Bệnh nhân này đã có lịch khám khác trùng khung giờ vừa chọn.");
                }

                patient = found;
            }
            else
            {
                patient = new PatientEntity
                {
                    Name = newName,
                    Phone = newPhone,
                    Gender = newGender,
                    Notes = "Bệnh nhân vãng lai tiếp nhận tại quầy"
                };
                db.Patients.Add(patient);
                await db.SaveChangesAsync(ct);
            }

            var shift = await db.Shifts
                .Include(s => s.Doctor).ThenInclude(d => d.Specialty)
                .FirstOrDefaultAsync(s => s.Id == slot.ShiftId && s.DoctorId == slot.DoctorId, ct);

            if (shift is null || !shift.Doctor.IsActive)
            {
                await tx.RollbackAsync(ct);
                return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.NotFound, "Ca làm việc vừa thay đổi, không thể tiếp nhận. Vui lòng thử lại.");
            }

            var existingNumbers = await db.Visits.AsNoTracking()
                .Where(v => v.DoctorId == slot.DoctorId && v.Start >= dayStart && v.Start < dayEnd && v.QueueNumber != null)
                .Select(v => v.QueueNumber!.Value)
                .ToListAsync(ct);

            int queueNumber = QueueEngine.ComputeNextQueueNumber(existingNumbers);

            var inv = CultureInfo.InvariantCulture;
            var bookingCode = $"CF-{slot.Start.ToString("yyyyMMdd", inv)}-{Random.Shared.Next(1000, 9999)}";
            while (await db.Visits.AnyAsync(v => v.BookingCode == bookingCode, ct))
            {
                bookingCode = $"CF-{slot.Start.ToString("yyyyMMdd", inv)}-{Random.Shared.Next(1000, 9999)}";
            }

            var visit = new VisitEntity
            {
                BookingCode = bookingCode,
                PatientId = patient.Id,
                DoctorId = slot.DoctorId,
                ShiftId = slot.ShiftId,
                Start = DateTime.SpecifyKind(slot.Start, DateTimeKind.Unspecified),
                End = DateTime.SpecifyKind(slot.End, DateTimeKind.Unspecified),
                PreferredAt = DateTime.SpecifyKind(vnNow, DateTimeKind.Unspecified),
                Status = VisitStatus.Confirmed,
                Reason = string.IsNullOrWhiteSpace(cmd.Reason) ? "Khám trực tiếp tại phòng khám" : cmd.Reason.Trim(),
                MatchScore = Math.Clamp(slot.MatchScore, 0, 100),
                CreatedAtUtc = utcNow.UtcDateTime,
                UpdatedAtUtc = utcNow.UtcDateTime,
                CheckedInAtUtc = utcNow.UtcDateTime,
                QueueNumber = queueNumber,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };

            db.Visits.Add(visit);
            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = utcNow.UtcDateTime,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = actor.Role.ToString(),
                Action = "WALKIN_CHECKED_IN",
                EntityType = "Visit",
                EntityRef = bookingCode,
                Summary = $"Tiếp nhận khách vãng lai {patient.Name} · {bookingCode} · STT #{queueNumber:00} · Phòng {room}"
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            visit.Patient = patient;
            visit.Doctor = shift.Doctor;
            visit.Shift = shift;

            await realtime.PublishQueueChangedAsync(new QueueChangedEvent(
                room, shift.Doctor.Name, visit.BookingCode, queueNumber,
                QueueEngine.MaskPatientName(patient.Name), vnNow, "CHECKED_IN"), ct);

            await realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
                "WALKIN_CHECKED_IN", visit.DoctorId, today.ToString("yyyy-MM-dd", inv),
                visit.BookingCode, actor.FullName, actor.Role.ToString(),
                $"Tiếp nhận khách vãng lai {visit.BookingCode} · STT #{queueNumber:00} ({room})",
                vnNow, utcNow.ToUnixTimeMilliseconds()), ct);

            var visitDto = MapVisit(visit, room);
            return AppResult<CheckInTicketResultDto>.Ok(new CheckInTicketResultDto(visitDto, queueNumber, AlreadyCheckedIn: false));
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            return AppResult<CheckInTicketResultDto>.Fail(AppErrorCode.Conflict, "Xung đột dữ liệu đồng thời khi tiếp nhận khách vãng lai. Vui lòng thử lại.");
        }
    }

    private async Task<int?> ResolvePatientRecipientUserIdAsync(int patientId, int? guardianUserId, CancellationToken ct)
    {
        var uid = await db.AppUsers.AsNoTracking()
            .Where(u => u.PatientId == patientId)
            .Select(u => (int?)u.Id)
            .FirstOrDefaultAsync(ct);
        return uid ?? guardianUserId;
    }

    private static string FormatDoctorLabel(string doctorName) =>
        doctorName.StartsWith("BS.", StringComparison.OrdinalIgnoreCase)
            ? doctorName
            : $"BS. {doctorName}";

    private static VisitDetailDto MapVisit(VisitEntity visit, string? overrideRoom = null)
    {
        var room = !string.IsNullOrWhiteSpace(overrideRoom)
            ? overrideRoom
            : (string.IsNullOrWhiteSpace(visit.Shift.ClinicRoom) ? visit.Doctor.ClinicRoom : visit.Shift.ClinicRoom);

        return new VisitDetailDto(
            visit.Id,
            visit.BookingCode,
            visit.PatientId,
            visit.Patient.Name,
            visit.Patient.Phone,
            visit.Patient.Gender,
            visit.Patient.DateOfBirth,
            visit.DoctorId,
            visit.Doctor.Name,
            visit.Doctor.Title,
            visit.Doctor.SpecialtyId,
            visit.Doctor.Specialty.Name,
            visit.ShiftId,
            room,
            visit.Start,
            visit.End,
            visit.PreferredAt,
            visit.Status,
            visit.Reason,
            visit.CancelReason,
            visit.MatchScore,
            BookingPolicy.ToVietnamTime(visit.CreatedAtUtc),
            BookingPolicy.ToVietnamTime(visit.UpdatedAtUtc),
            visit.ConcurrencyStamp,
            visit.CheckedInAtUtc.HasValue ? BookingPolicy.ToVietnamTime(visit.CheckedInAtUtc.Value) : null,
            visit.QueueNumber,
            visit.Rating,
            visit.RatingComment,
            visit.StartedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(visit.StartedAtUtc.Value) : null,
            visit.CompletedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(visit.CompletedAtUtc.Value) : null,
            visit.Diagnosis,
            visit.DoctorAdvice,
            visit.FollowUpDate);
    }
}

public sealed class OutboxUseCase(
    CareFlowDbContext db,
    INotificationUseCase notifications,
    TimeProvider clock) : IOutboxUseCase
{
    public async Task<IReadOnlyList<OutboxMessageDto>> GetMessagesAsync(string channel = "all", int take = 100, CancellationToken ct = default)
    {
        var q = db.OutboxMessages.AsNoTracking().AsQueryable();
        if (channel is "Email" or "SMS" or "InApp") q = q.Where(m => m.Channel == channel);

        var list = await q.OrderByDescending(m => m.CreatedAtUtc).ThenByDescending(m => m.Id)
            .Take(Math.Clamp(take, 10, 300)).ToListAsync(ct);

        return list.Select(m => new OutboxMessageDto(
            m.Id, m.VisitId, m.Channel, m.RecipientAddress, m.Subject, m.Body,
            m.ReminderType, m.Status, BookingPolicy.ToVietnamTime(m.CreatedAtUtc))).ToArray();
    }

    public async Task<ReminderRunResultDto> RunDueRemindersAsync(CancellationToken ct = default)
    {
        var utcNow = clock.GetUtcNow();
        var nowVn = BookingPolicy.ToVietnamNow(utcNow);
        var horizon24h = nowVn.AddHours(24);

        var upcoming = await db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .Where(v => (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed) &&
                        v.Start > nowVn && v.Start <= horizon24h)
            .OrderBy(v => v.Start)
            .ToListAsync(ct);

        if (upcoming.Count == 0) return new ReminderRunResultDto(0, 0);

        var visitIds = upcoming.Select(v => v.Id).ToArray();
        var alreadySent = (await db.OutboxMessages.AsNoTracking()
            .Where(m => m.VisitId != null && visitIds.Contains(m.VisitId.Value))
            .Select(m => new { VisitId = m.VisitId!.Value, m.ReminderType })
            .ToListAsync(ct))
            .Select(x => (x.VisitId, x.ReminderType))
            .ToHashSet();

        var patientIds = upcoming.Select(v => v.PatientId).Distinct().ToArray();
        var userByPatient = await db.AppUsers.AsNoTracking()
            .Where(u => u.PatientId != null && patientIds.Contains(u.PatientId.Value))
            .ToDictionaryAsync(u => u.PatientId!.Value, u => u.Id, ct);

        int sent24h = 0, sent2h = 0;
        var inv = CultureInfo.InvariantCulture;

        foreach (var v in upcoming)
        {
            var remaining = v.Start - nowVn;
            string? reminderType = null;
            if (remaining <= TimeSpan.FromHours(2) && !alreadySent.Contains((v.Id, "2h")))
            {
                reminderType = "2h";
            }
            else if (remaining <= TimeSpan.FromHours(24) && remaining > TimeSpan.FromHours(2) && !alreadySent.Contains((v.Id, "24h")))
            {
                reminderType = "24h";
            }

            if (reminderType is null) continue;

            var room = string.IsNullOrWhiteSpace(v.Shift.ClinicRoom) ? v.Doctor.ClinicRoom : v.Shift.ClinicRoom;
            var recipientUserId = v.Patient.GuardianUserId
                ?? (userByPatient.TryGetValue(v.PatientId, out var uid) ? uid : (int?)null);
            var hasEmail = !string.IsNullOrWhiteSpace(v.Patient.Email);
            var channel = hasEmail ? "Email" : "SMS";
            var address = hasEmail ? v.Patient.Email : (string.IsNullOrWhiteSpace(v.Patient.Phone) ? "in-app" : v.Patient.Phone);
            var leadText = reminderType == "2h" ? "còn dưới 2 giờ nữa" : "trong vòng 24 giờ tới";

            var subject = $"[CareFlow] Nhắc lịch khám {v.BookingCode} ({v.Start.ToString("HH:mm dd/MM/yyyy", inv)})";
            var body = $"Xin chào {v.Patient.Name}, lịch khám {v.Doctor.Specialty.Name} với {v.Doctor.Name} tại phòng {room} sẽ bắt đầu {leadText} ({v.Start.ToString("HH:mm dd/MM/yyyy", inv)}). Vui lòng đến trước 10-15 phút và xuất trình mã QR {v.BookingCode}.";

            db.OutboxMessages.Add(new OutboxMessageEntity
            {
                VisitId = v.Id,
                RecipientUserId = recipientUserId,
                Channel = channel,
                RecipientAddress = address,
                Subject = subject,
                Body = body,
                ReminderType = reminderType,
                Status = "Delivered",
                CreatedAtUtc = utcNow.UtcDateTime
            });

            alreadySent.Add((v.Id, reminderType));
            if (reminderType == "2h") sent2h++; else sent24h++;

            if (recipientUserId.HasValue)
            {
                await notifications.CreateAndPublishAsync(
                    recipientUserId.Value,
                    reminderType == "2h" ? $"Sắp đến giờ khám ({v.Start:HH:mm})" : $"Nhắc lịch khám ngày {v.Start:dd/MM}",
                    $"Mã {v.BookingCode} · {v.Doctor.Name} · Phòng {room}. Bấm để mở Phiếu hẹn QR.",
                    $"/Appointments/Ticket/{v.Id}",
                    "info",
                    ct);
            }
        }

        if (sent24h > 0 || sent2h > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return new ReminderRunResultDto(sent24h, sent2h);
    }
}

public sealed class FamilyUseCase(CareFlowDbContext db, TimeProvider clock) : IFamilyUseCase
{
    public async Task<IReadOnlyList<FamilyDependentDto>> GetDependentsAsync(ActorContext actor, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Patient) return [];

        var list = await db.Patients.AsNoTracking()
            .Include(p => p.Visits)
            .Where(p => p.GuardianUserId == actor.UserId)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        return list.Select(p => new FamilyDependentDto(
            p.Id, p.Name, p.DateOfBirth, p.Gender, p.Phone, p.Relationship, p.Notes,
            p.Visits.Count(v => v.Status is VisitStatus.Pending or VisitStatus.Confirmed or VisitStatus.InProgress))).ToArray();
    }

    public async Task<IReadOnlyList<BookablePatientOptionDto>> GetBookablePatientsAsync(ActorContext actor, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Patient || actor.PatientId is null) return [];

        var self = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == actor.PatientId.Value, ct);
        var dependents = await db.Patients.AsNoTracking()
            .Where(p => p.GuardianUserId == actor.UserId)
            .OrderBy(p => p.Id)
            .ToListAsync(ct);

        var options = new List<BookablePatientOptionDto>(1 + dependents.Count);
        if (self is not null)
        {
            options.Add(new BookablePatientOptionDto(self.Id, self.Name, $"{self.Name} (Bản thân)"));
        }
        foreach (var d in dependents)
        {
            var rel = string.IsNullOrWhiteSpace(d.Relationship) ? "Người thân" : d.Relationship;
            options.Add(new BookablePatientOptionDto(d.Id, d.Name, $"{d.Name} ({rel})"));
        }
        return options;
    }

    public async Task<AppResult<FamilyDependentDto>> CreateDependentAsync(ActorContext actor, SaveDependentCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Patient)
            return AppResult<FamilyDependentDto>.Fail(AppErrorCode.Forbidden, "Chỉ tài khoản Bệnh nhân mới quản lý hồ sơ người thân.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            return AppResult<FamilyDependentDto>.Fail(AppErrorCode.Validation, "Họ tên người thân không được để trống.");

        var count = await db.Patients.CountAsync(p => p.GuardianUserId == actor.UserId, ct);
        if (count >= 10)
            return AppResult<FamilyDependentDto>.Fail(AppErrorCode.PolicyViolation, "Mỗi tài khoản chỉ quản lý tối đa 10 hồ sơ người thân.");

        var entity = new PatientEntity
        {
            Name = name,
            DateOfBirth = cmd.DateOfBirth,
            Gender = string.IsNullOrWhiteSpace(cmd.Gender) ? "Khác" : cmd.Gender.Trim(),
            Phone = (cmd.Phone ?? "").Trim(),
            Relationship = string.IsNullOrWhiteSpace(cmd.Relationship) ? "Người thân" : cmd.Relationship.Trim(),
            Notes = (cmd.Notes ?? "").Trim(),
            GuardianUserId = actor.UserId
        };

        db.Patients.Add(entity);
        await db.SaveChangesAsync(ct);

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "DEPENDENT_CREATED",
            EntityType = "Patient",
            EntityRef = $"PAT-{entity.Id}",
            Summary = $"Thêm hồ sơ người thân {entity.Name} ({entity.Relationship})"
        });
        await db.SaveChangesAsync(ct);

        return AppResult<FamilyDependentDto>.Ok(new FamilyDependentDto(
            entity.Id, entity.Name, entity.DateOfBirth, entity.Gender, entity.Phone, entity.Relationship, entity.Notes, 0));
    }

    public async Task<AppResult> UpdateDependentAsync(ActorContext actor, int dependentPatientId, SaveDependentCommand cmd, CancellationToken ct = default)
    {
        var entity = await db.Patients.FirstOrDefaultAsync(p => p.Id == dependentPatientId && p.GuardianUserId == actor.UserId, ct);
        if (entity is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy hồ sơ người thân thuộc tài khoản của bạn.");

        var name = (cmd.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            return AppResult.Fail(AppErrorCode.Validation, "Họ tên người thân không được để trống.");

        entity.Name = name;
        entity.DateOfBirth = cmd.DateOfBirth;
        entity.Gender = string.IsNullOrWhiteSpace(cmd.Gender) ? "Khác" : cmd.Gender.Trim();
        entity.Phone = (cmd.Phone ?? "").Trim();
        entity.Relationship = string.IsNullOrWhiteSpace(cmd.Relationship) ? "Người thân" : cmd.Relationship.Trim();
        entity.Notes = (cmd.Notes ?? "").Trim();
        entity.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(entity.Id);
    }

    public async Task<AppResult> DeleteDependentAsync(ActorContext actor, int dependentPatientId, CancellationToken ct = default)
    {
        var entity = await db.Patients.Include(p => p.Visits)
            .FirstOrDefaultAsync(p => p.Id == dependentPatientId && p.GuardianUserId == actor.UserId, ct);
        if (entity is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy hồ sơ người thân.");
        if (entity.Visits.Count > 0)
            return AppResult.Fail(AppErrorCode.PolicyViolation, "Không thể xóa hồ sơ người thân đã phát sinh lịch hẹn để bảo toàn lịch sử.");

        db.Patients.Remove(entity);
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(dependentPatientId);
    }
}

public sealed class FeedbackUseCase(CareFlowDbContext db, TimeProvider clock) : IFeedbackUseCase
{
    public async Task<AppResult> SubmitFeedbackAsync(ActorContext actor, SubmitFeedbackCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Patient)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ tài khoản Bệnh nhân mới gửi đánh giá trải nghiệm đặt lịch.");
        if (cmd.Rating is < 1 or > 5)
            return AppResult.Fail(AppErrorCode.Validation, "Điểm đánh giá phải từ 1 đến 5 sao.");

        var visit = await db.Visits.Include(v => v.Patient).FirstOrDefaultAsync(v => v.Id == cmd.VisitId, ct);
        if (visit is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");

        bool ownsVisit = visit.PatientId == actor.PatientId || visit.Patient.GuardianUserId == actor.UserId;
        if (!ownsVisit)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bạn không có quyền đánh giá lịch hẹn của người khác.");
        var policy = BookingPolicy.CanSubmitFeedback(visit.Status, visit.CheckedInAtUtc.HasValue);
        if (!policy.Allowed)
            return AppResult.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);

        visit.Rating = cmd.Rating;
        visit.RatingComment = string.IsNullOrWhiteSpace(cmd.Comment) ? null : cmd.Comment.Trim()[..Math.Min(300, cmd.Comment.Trim().Length)];
        visit.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "VISIT_RATED",
            EntityType = "Visit",
            EntityRef = visit.BookingCode,
            Summary = $"Đánh giá trải nghiệm đặt lịch & đón tiếp {visit.BookingCode}: {cmd.Rating}/5 sao"
        });

        await db.SaveChangesAsync(ct);
        return AppResult.Ok(visit.Id);
    }
}

public sealed class SystemToolsUseCase(
    CareFlowDbContext db,
    DatabaseSeeder seeder,
    CareFlowDatabaseOptions dbOptions,
    TimeProvider clock) : ISystemToolsUseCase
{
    public async Task<SystemStatusDto> GetStatusAsync(CancellationToken ct = default) => new(
        dbOptions.Provider,
        await db.Specialties.CountAsync(ct),
        await db.Doctors.CountAsync(ct),
        await db.Patients.CountAsync(ct),
        await db.Visits.CountAsync(ct),
        await db.OutboxMessages.CountAsync(ct),
        await db.Notifications.CountAsync(ct),
        dbOptions.SeedInitialData);

    public async Task<AppResult<(byte[] Bytes, string FileName)>> CreateSqliteBackupAsync(ActorContext actor, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult<(byte[] Bytes, string FileName)>.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên được phép sao lưu dữ liệu.");
        if (!db.Database.IsSqlite())
            return AppResult<(byte[] Bytes, string FileName)>.Fail(AppErrorCode.PolicyViolation, "Sao lưu trực tiếp tệp .db chỉ khả dụng ở chế độ SQLite. Với SQL Server, hãy dùng lệnh BACKUP DATABASE.");

        var tempFile = Path.Combine(Path.GetTempPath(), $"careflow-backup-{Guid.NewGuid():N}.db");
        try
        {
            var srcConn = (SqliteConnection)db.Database.GetDbConnection();
            bool shouldClose = srcConn.State != System.Data.ConnectionState.Open;
            if (shouldClose) await srcConn.OpenAsync(ct);
            try
            {
                await using var destConn = new SqliteConnection($"Data Source={tempFile}");
                await destConn.OpenAsync(ct);
                srcConn.BackupDatabase(destConn);
                await destConn.CloseAsync();
                SqliteConnection.ClearPool(destConn);
            }
            finally
            {
                if (shouldClose) await srcConn.CloseAsync();
            }

            var bytes = await File.ReadAllBytesAsync(tempFile, ct);
            var vnNow = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
            var fileName = $"careflow-backup-{vnNow:yyyyMMdd-HHmm}.db";

            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = actor.Role.ToString(),
                Action = "SYSTEM_BACKUP",
                EntityType = "System",
                EntityRef = fileName,
                Summary = $"Tải bản sao lưu CSDL ({bytes.Length / 1024} KB)"
            });
            await db.SaveChangesAsync(ct);

            return AppResult<(byte[] Bytes, string FileName)>.Ok((bytes, fileName));
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    public async Task<AppResult> ResetDemoDataAsync(ActorContext actor, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên được phép khôi phục dữ liệu mẫu.");
        if (!dbOptions.SeedInitialData)
            return AppResult.Fail(AppErrorCode.PolicyViolation, "Tính năng khôi phục dữ liệu mẫu chỉ khả dụng ở môi trường thử nghiệm.");

        await seeder.ResetAndReseedAsync("FullSample", ct);
        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "SYSTEM_DEMO_RESET",
            EntityType = "System",
            EntityRef = DatabaseSeeder.CurrentSeedName,
            Summary = "Khôi phục bộ dữ liệu mẫu đầy đủ"
        });
        await db.SaveChangesAsync(ct);
        return AppResult.Ok();
    }

    public async Task<AppResult> ClearOperationalDataAsync(ActorContext actor, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Admin)
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên được phép đưa dữ liệu về trạng thái sạch.");
        if (!dbOptions.SeedInitialData)
            return AppResult.Fail(AppErrorCode.PolicyViolation, "Tính năng đưa dữ liệu về trạng thái sạch chỉ khả dụng ở môi trường thử nghiệm.");

        await seeder.ResetAndReseedAsync("Minimal", ct);
        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "SYSTEM_CLEAN_RESET",
            EntityType = "System",
            EntityRef = DatabaseSeeder.MinimalSeedName,
            Summary = "Đưa dữ liệu về trạng thái sạch (0 lịch hẹn mẫu)"
        });
        await db.SaveChangesAsync(ct);
        return AppResult.Ok();
    }
}
