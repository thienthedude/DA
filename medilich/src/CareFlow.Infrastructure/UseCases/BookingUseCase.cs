using System.Data;
using System.Globalization;
using CareFlow.Application.Common;
using CareFlow.Application.Contracts;
using CareFlow.Application.Realtime;
using CareFlow.Application.UseCases;
using CareFlow.Domain;
using CareFlow.Infrastructure.Concurrency;
using CareFlow.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace CareFlow.Infrastructure.UseCases;

public sealed class BookingUseCase(
    CareFlowDbContext db,
    KeyedAsyncLock keyedLock,
    IRealtimeNotifier realtime,
    TimeProvider clock,
    INotificationUseCase? notifications = null,
    IWaitlistUseCase? waitlist = null) : IBookingUseCase
{
    public async Task<AppResult<VisitDetailDto>> CreateBookingAsync(
        ActorContext actor,
        CreateBookingCommand cmd,
        CancellationToken ct = default)
    {
        if (actor.Role == UserRole.Doctor)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bác sĩ không trực tiếp đặt lịch hộ bệnh nhân. Vui lòng dùng tài khoản Bệnh nhân, Lễ tân hoặc Quản trị viên.");

        int targetPatientId;
        if (actor.Role == UserRole.Patient)
        {
            if (cmd.PatientId == 0 || cmd.PatientId == actor.PatientId)
            {
                targetPatientId = actor.PatientId ?? 0;
            }
            else
            {
                bool isDependent = await db.Patients.AsNoTracking()
                    .AnyAsync(p => p.Id == cmd.PatientId && p.GuardianUserId == actor.UserId, ct);
                if (!isDependent)
                    return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bạn không có quyền đặt lịch cho hồ sơ bệnh nhân khác.");
                targetPatientId = cmd.PatientId;
            }
        }
        else
        {
            targetPatientId = cmd.PatientId;
        }

        if (targetPatientId <= 0)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Không xác định được hồ sơ bệnh nhân cần đặt lịch.");

        var utcNow = clock.GetUtcNow();
        var nowVietnam = BookingPolicy.ToVietnamNow(utcNow);
        if (cmd.Start < nowVietnam)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.PolicyViolation, "Không thể đặt khung giờ đã qua theo giờ Việt Nam (UTC+7).");

        using var _ = await keyedLock.AcquireAsync([$"doctor:{cmd.DoctorId}", $"patient:{targetPatientId}"], ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        try
        {
            await AcquireSqlServerDoctorLocksAsync([cmd.DoctorId], ct);

            var patient = await db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == targetPatientId, ct);
            if (patient is null)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Hồ sơ bệnh nhân không tồn tại.");
            }

            var shift = await db.Shifts.Include(s => s.Doctor).ThenInclude(d => d.Specialty)
                .FirstOrDefaultAsync(s => s.Id == cmd.ShiftId && s.DoctorId == cmd.DoctorId, ct);

            if (shift is null || !shift.Doctor.IsActive)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Ca làm việc hoặc bác sĩ đã chọn hiện không khả dụng.");
            }

            if (!BookingPolicy.IsValidSlotOnShift(shift.ToDomain(), cmd.Start, cmd.End))
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Khung giờ không thuộc ca làm việc hoặc không khớp thời lượng khám.");
            }

            bool doctorConflict = await db.Visits.AnyAsync(v =>
                v.DoctorId == cmd.DoctorId &&
                (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
                v.Start < cmd.End && v.End > cmd.Start, ct);

            if (doctorConflict)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Khung giờ này vừa được đặt bởi người khác. Vui lòng chọn khung giờ trống khác.");
            }

            bool doctorBlocked = await db.DoctorBlockouts.AnyAsync(b =>
                b.DoctorId == cmd.DoctorId && b.Start < cmd.End && b.End > cmd.Start, ct);
            if (doctorBlocked)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Bác sĩ vừa tạm chặn khung giờ này. Vui lòng chọn khung giờ trống khác.");
            }

            bool patientConflict = await db.Visits.AnyAsync(v =>
                v.PatientId == targetPatientId &&
                (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
                v.Start < cmd.End && v.End > cmd.Start, ct);

            if (patientConflict)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Bệnh nhân đã có một lịch khám khác trùng khoảng thời gian này.");
            }

            var inv = CultureInfo.InvariantCulture;
            var bookingCode = $"CF-{cmd.Start.ToString("yyyyMMdd", inv)}-{Random.Shared.Next(1000, 9999)}";
            while (await db.Visits.AnyAsync(v => v.BookingCode == bookingCode, ct))
            {
                bookingCode = $"CF-{cmd.Start.ToString("yyyyMMdd", inv)}-{Random.Shared.Next(1000, 9999)}";
            }

            var visit = new VisitEntity
            {
                BookingCode = bookingCode,
                PatientId = targetPatientId,
                DoctorId = cmd.DoctorId,
                ShiftId = cmd.ShiftId,
                Start = DateTime.SpecifyKind(cmd.Start, DateTimeKind.Unspecified),
                End = DateTime.SpecifyKind(cmd.End, DateTimeKind.Unspecified),
                PreferredAt = DateTime.SpecifyKind(cmd.PreferredAt, DateTimeKind.Unspecified),
                Status = (actor.Role is UserRole.Admin or UserRole.Receptionist && cmd.AutoConfirm) ? VisitStatus.Confirmed : VisitStatus.Pending,
                Reason = string.IsNullOrWhiteSpace(cmd.Reason) ? "Khám ngoại trú theo lịch hẹn" : cmd.Reason.Trim(),
                MatchScore = Math.Clamp(cmd.MatchScore, 0, 100),
                CreatedAtUtc = utcNow.UtcDateTime,
                UpdatedAtUtc = utcNow.UtcDateTime,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };

            db.Visits.Add(visit);
            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = utcNow.UtcDateTime,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = actor.Role.ToString(),
                Action = "BOOK_CREATED",
                EntityType = "Visit",
                EntityRef = bookingCode,
                Summary = $"Đặt lịch {bookingCode} cho {patient.Name} · {shift.Doctor.Name} ({visit.Start:HH:mm dd/MM/yyyy})"
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            var dto = MapVisit(visit, patient, shift.Doctor, shift);
            await PublishAsync("BOOK_CREATED", visit.DoctorId, visit.Start, visit.BookingCode, actor,
                $"Vừa đặt lịch mới {visit.BookingCode} ({visit.Start:HH:mm dd/MM})", ct);

            await NotifyDoctorUserAsync(visit.DoctorId,
                $"Lịch hẹn mới {visit.BookingCode}",
                $"Bệnh nhân {patient.Name} đặt khám lúc {visit.Start:HH:mm dd/MM/yyyy} ({shift.Doctor.Specialty.Name}).",
                "/Doctor/Schedule", "info", ct);

            if (actor.Role is UserRole.Admin or UserRole.Receptionist)
            {
                var creatorLabel = actor.Role == UserRole.Receptionist ? "Lễ tân" : "Quản trị viên";
                await NotifyPatientUserAsync(visit.PatientId,
                    $"Đã đặt lịch hẹn {visit.BookingCode}",
                    $"{creatorLabel} đã đặt lịch khám với {shift.Doctor.Name} lúc {visit.Start:HH:mm dd/MM/yyyy}.",
                    $"/Appointments/Ticket/{visit.Id}", "success", ct);
            }

            return AppResult<VisitDetailDto>.Ok(dto);
        }
        catch (DbUpdateConcurrencyException)
        {
            await tx.RollbackAsync(ct);
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.ConcurrencyConflict, "Xung đột cập nhật đồng thời. Vui lòng thử lại.");
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Không thể lưu lịch hẹn do xung đột dữ liệu đồng thời.");
        }
    }

    public async Task<AppResult<VisitDetailDto>> RescheduleBookingAsync(
        ActorContext actor,
        RescheduleBookingCommand cmd,
        CancellationToken ct = default)
    {
        var meta = await db.Visits.AsNoTracking()
            .Where(v => v.Id == cmd.VisitId)
            .Select(v => new { v.Id, v.PatientId, v.Patient.GuardianUserId, v.DoctorId })
            .FirstOrDefaultAsync(ct);

        if (meta is null) return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn cần đổi.");
        if (actor.Role == UserRole.Patient && meta.PatientId != actor.PatientId && meta.GuardianUserId != actor.UserId)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bạn không có quyền đổi lịch hẹn của bệnh nhân khác.");
        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được thao tác trên lịch khám thuộc mình phụ trách.");

        var utcNow = clock.GetUtcNow();
        var nowVietnam = BookingPolicy.ToVietnamNow(utcNow);
        if (cmd.NewStart < nowVietnam)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.PolicyViolation, "Không thể đổi sang khung giờ đã qua theo giờ Việt Nam (UTC+7).");

        var doctorIds = new[] { meta.DoctorId, cmd.NewDoctorId }.Distinct().OrderBy(x => x).ToArray();
        using var _ = await keyedLock.AcquireAsync(doctorIds.Select(id => $"doctor:{id}").Append($"patient:{meta.PatientId}"), ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        try
        {
            await AcquireSqlServerDoctorLocksAsync(doctorIds, ct);

            var visit = await db.Visits.Include(v => v.Patient).FirstOrDefaultAsync(v => v.Id == cmd.VisitId, ct);
            if (visit is null)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Lịch hẹn không còn tồn tại.");
            }

            if (!string.IsNullOrWhiteSpace(cmd.ExpectedConcurrencyStamp) &&
                !string.Equals(visit.ConcurrencyStamp, cmd.ExpectedConcurrencyStamp, StringComparison.Ordinal))
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.ConcurrencyConflict, "Lịch hẹn này vừa được người khác cập nhật trước đó. Vui lòng tải lại trang.");
            }

            var policy = BookingPolicy.CanReschedule(actor.Role, visit.Status, visit.Start, nowVietnam);
            if (!policy.Allowed)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);
            }

            var newShift = await db.Shifts.Include(s => s.Doctor).ThenInclude(d => d.Specialty)
                .FirstOrDefaultAsync(s => s.Id == cmd.NewShiftId && s.DoctorId == cmd.NewDoctorId, ct);
            if (newShift is null || !newShift.Doctor.IsActive)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Ca làm việc mới không khả dụng. Lịch hẹn cũ vẫn được giữ nguyên.");
            }

            if (!BookingPolicy.IsValidSlotOnShift(newShift.ToDomain(), cmd.NewStart, cmd.NewEnd))
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Validation, "Khung giờ mới không khớp ca làm việc. Lịch hẹn cũ vẫn được giữ nguyên.");
            }

            bool docConflict = await db.Visits.AnyAsync(v =>
                v.Id != visit.Id && v.DoctorId == cmd.NewDoctorId &&
                (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
                v.Start < cmd.NewEnd && v.End > cmd.NewStart, ct);
            if (docConflict)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Khung giờ mới đã có người đặt. Lịch hẹn cũ của bạn vẫn được giữ nguyên.");
            }

            bool docBlocked = await db.DoctorBlockouts.AnyAsync(b =>
                b.DoctorId == cmd.NewDoctorId && b.Start < cmd.NewEnd && b.End > cmd.NewStart, ct);
            if (docBlocked)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Khung giờ mới đang bị bác sĩ chặn nghỉ/họp. Lịch hẹn cũ vẫn được giữ nguyên.");
            }

            bool patConflict = await db.Visits.AnyAsync(v =>
                v.Id != visit.Id && v.PatientId == visit.PatientId &&
                (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
                v.Start < cmd.NewEnd && v.End > cmd.NewStart, ct);
            if (patConflict)
            {
                await tx.RollbackAsync(ct);
                return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Bệnh nhân đã có lịch khám khác trùng khung giờ mới. Lịch hẹn cũ vẫn được giữ nguyên.");
            }

            var oldTimeLabel = visit.Start.ToString("HH:mm dd/MM", CultureInfo.InvariantCulture);
            visit.DoctorId = cmd.NewDoctorId;
            visit.ShiftId = cmd.NewShiftId;
            visit.Start = DateTime.SpecifyKind(cmd.NewStart, DateTimeKind.Unspecified);
            visit.End = DateTime.SpecifyKind(cmd.NewEnd, DateTimeKind.Unspecified);
            visit.PreferredAt = DateTime.SpecifyKind(cmd.PreferredAt, DateTimeKind.Unspecified);
            visit.MatchScore = Math.Clamp(cmd.MatchScore, 0, 100);
            visit.UpdatedAtUtc = utcNow.UtcDateTime;
            visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

            if (actor.Role == UserRole.Patient && visit.Status == VisitStatus.Confirmed)
            {
                visit.Status = VisitStatus.Pending;
            }

            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = utcNow.UtcDateTime,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = actor.Role.ToString(),
                Action = "BOOK_RESCHEDULED",
                EntityType = "Visit",
                EntityRef = visit.BookingCode,
                Summary = $"Đổi lịch {visit.BookingCode} từ {oldTimeLabel} sang {visit.Start:HH:mm dd/MM/yyyy} ({newShift.Doctor.Name})"
            });

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            var dto = MapVisit(visit, visit.Patient, newShift.Doctor, newShift);
            await PublishAsync("BOOK_RESCHEDULED", visit.DoctorId, visit.Start, visit.BookingCode, actor,
                $"Lịch {visit.BookingCode} vừa được đổi sang {visit.Start:HH:mm dd/MM}", ct);

            await NotifyDoctorUserAsync(visit.DoctorId,
                $"Lịch {visit.BookingCode} đã đổi giờ",
                $"Bệnh nhân {visit.Patient.Name} chuyển lịch sang {visit.Start:HH:mm dd/MM/yyyy}.",
                "/Doctor/Schedule", "info", ct);

            if (actor.Role != UserRole.Patient)
            {
                await NotifyPatientUserAsync(visit.PatientId,
                    $"Lịch {visit.BookingCode} đã được đổi khung giờ",
                    $"Lịch hẹn của bạn đã chuyển sang {visit.Start:HH:mm dd/MM/yyyy} với {newShift.Doctor.Name}.",
                    $"/Appointments/Ticket/{visit.Id}", "info", ct);
            }

            return AppResult<VisitDetailDto>.Ok(dto);
        }
        catch (DbUpdateConcurrencyException)
        {
            await tx.RollbackAsync(ct);
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.ConcurrencyConflict, "Xung đột cập nhật đồng thời. Lịch cũ vẫn được giữ nguyên.");
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Conflict, "Không thể đổi lịch do xung đột dữ liệu đồng thời. Lịch cũ vẫn được giữ nguyên.");
        }
    }

    public async Task<AppResult> ConfirmBookingAsync(
        ActorContext actor,
        int visitId,
        string? expectedStamp = null,
        CancellationToken ct = default)
    {
        var visit = await db.Visits.Include(v => v.Doctor).FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Doctor && visit.DoctorId != actor.DoctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được xác nhận lịch khám thuộc chuyên môn mình phụ trách.");

        if (!string.IsNullOrWhiteSpace(expectedStamp) && !string.Equals(visit.ConcurrencyStamp, expectedStamp, StringComparison.Ordinal))
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Lịch hẹn này vừa được thay đổi bởi người khác. Vui lòng tải lại.");

        var utcNow = clock.GetUtcNow();
        var policy = BookingPolicy.CanConfirm(actor.Role, visit.Status, visit.Start, BookingPolicy.ToVietnamNow(utcNow));
        if (!policy.Allowed) return AppResult.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);

        visit.Status = VisitStatus.Confirmed;
        visit.UpdatedAtUtc = utcNow.UtcDateTime;
        visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow.UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "BOOK_CONFIRMED",
            EntityType = "Visit",
            EntityRef = visit.BookingCode,
            Summary = $"Xác nhận lịch hẹn {visit.BookingCode} ({visit.Start:HH:mm dd/MM/yyyy})"
        });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Lịch hẹn vừa bị cập nhật đồng thời. Vui lòng tải lại.");
        }

        await PublishAsync("BOOK_CONFIRMED", visit.DoctorId, visit.Start, visit.BookingCode, actor,
            $"Lịch {visit.BookingCode} đã được xác nhận", ct);

        await NotifyPatientUserAsync(visit.PatientId,
            $"Lịch hẹn {visit.BookingCode} đã được xác nhận",
            $"Khung giờ {visit.Start:HH:mm dd/MM/yyyy} đã được xác nhận. Bấm để xem Phiếu hẹn QR.",
            $"/Appointments/Ticket/{visit.Id}", "success", ct);

        return AppResult.Ok(visit.Id);
    }

    public async Task<AppResult> CancelBookingAsync(
        ActorContext actor,
        int visitId,
        string? cancelReason,
        string? expectedStamp = null,
        CancellationToken ct = default)
    {
        var visit = await db.Visits.Include(v => v.Doctor).Include(v => v.Patient).FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Patient && visit.PatientId != actor.PatientId && visit.Patient.GuardianUserId != actor.UserId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bạn không có quyền hủy lịch hẹn của bệnh nhân khác.");
        if (actor.Role == UserRole.Doctor && visit.DoctorId != actor.DoctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được hủy lịch khám thuộc mình phụ trách.");

        if (!string.IsNullOrWhiteSpace(expectedStamp) && !string.Equals(visit.ConcurrencyStamp, expectedStamp, StringComparison.Ordinal))
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Lịch hẹn này vừa được cập nhật bởi người khác. Vui lòng tải lại.");

        var utcNow = clock.GetUtcNow();
        var policy = BookingPolicy.CanCancel(actor.Role, visit.Status, visit.Start, BookingPolicy.ToVietnamNow(utcNow));
        if (!policy.Allowed) return AppResult.Fail(AppErrorCode.PolicyViolation, policy.ErrorMessage!);

        visit.Status = VisitStatus.Cancelled;
        visit.CancelReason = string.IsNullOrWhiteSpace(cancelReason)
            ? (actor.Role == UserRole.Patient ? "Bệnh nhân chủ động hủy lịch" : "Cơ sở y tế điều phối hủy lịch")
            : cancelReason.Trim();
        visit.UpdatedAtUtc = utcNow.UtcDateTime;
        visit.ConcurrencyStamp = Guid.NewGuid().ToString("N");

        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow.UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "BOOK_CANCELLED",
            EntityType = "Visit",
            EntityRef = visit.BookingCode,
            Summary = $"Hủy lịch {visit.BookingCode} ({visit.Start:HH:mm dd/MM/yyyy}) — {visit.CancelReason}"
        });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return AppResult.Fail(AppErrorCode.ConcurrencyConflict, "Lịch hẹn vừa bị cập nhật đồng thời. Vui lòng tải lại.");
        }

        await PublishAsync("BOOK_CANCELLED", visit.DoctorId, visit.Start, visit.BookingCode, actor,
            $"Lịch {visit.BookingCode} vừa bị hủy — khung giờ {visit.Start:HH:mm dd/MM} đã trống trở lại", ct);

        if (actor.Role == UserRole.Patient)
        {
            await NotifyDoctorUserAsync(visit.DoctorId,
                $"Lịch hẹn {visit.BookingCode} đã bị hủy",
                $"Bệnh nhân đã hủy khung {visit.Start:HH:mm dd/MM/yyyy} ({visit.CancelReason}).",
                "/Doctor/Schedule", "warning", ct);
        }
        else
        {
            await NotifyPatientUserAsync(visit.PatientId,
                $"Lịch hẹn {visit.BookingCode} đã bị hủy",
                $"Khung {visit.Start:HH:mm dd/MM/yyyy} đã được hủy ({visit.CancelReason}).",
                "/Appointments", "warning", ct);
        }

        if (waitlist is not null && visit.Start > BookingPolicy.ToVietnamNow(utcNow))
        {
            await waitlist.NotifyMatchingWaitersAsync(visit.Doctor.SpecialtyId, visit.DoctorId, visit.Doctor.Name, visit.Start, ct);
        }

        return AppResult.Ok(visit.Id);
    }

    public async Task<AppResult> CheckInVisitAsync(ActorContext actor, int visitId, CancellationToken ct = default)
    {
        if (actor.Role == UserRole.Patient)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bệnh nhân không có quyền đánh dấu tiếp đón.");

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

        if (meta is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Doctor && meta.DoctorId != actor.DoctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ được tiếp đón lịch hẹn thuộc mình phụ trách.");

        using var _ = await keyedLock.AcquireAsync([$"queue:{meta.Room}:{meta.Day:yyyyMMdd}"], ct);

        var visit = await db.Visits
            .Include(v => v.Patient)
            .Include(v => v.Doctor)
            .FirstOrDefaultAsync(v => v.Id == visitId, ct);
        if (visit is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (visit.Status is VisitStatus.Cancelled or VisitStatus.Completed or VisitStatus.NoShow)
            return AppResult.Fail(AppErrorCode.PolicyViolation, "Không thể tiếp đón lịch hẹn đã hủy, đã hoàn tất hoặc vắng mặt.");

        var utcNow = clock.GetUtcNow();
        if (visit.Status == VisitStatus.Pending) visit.Status = VisitStatus.Confirmed;
        if (!visit.QueueNumber.HasValue)
        {
            var dayStart = meta.Day.ToDateTime(TimeOnly.MinValue);
            var dayEnd = meta.Day.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var existingNumbers = await db.Visits.AsNoTracking()
                .Where(v => v.DoctorId == visit.DoctorId && v.Start >= dayStart && v.Start < dayEnd && v.QueueNumber != null)
                .Select(v => v.QueueNumber!.Value)
                .ToListAsync(ct);
            visit.QueueNumber = QueueEngine.ComputeNextQueueNumber(existingNumbers);
        }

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
            Summary = $"Đánh dấu đã tiếp đón lịch hẹn {visit.BookingCode} · STT #{visit.QueueNumber:00} ({meta.Room})"
        });

        await db.SaveChangesAsync(ct);

        var vnNow = BookingPolicy.ToVietnamNow(utcNow);
        await realtime.PublishQueueChangedAsync(new QueueChangedEvent(
            meta.Room, visit.Doctor.Name, visit.BookingCode, visit.QueueNumber.Value,
            QueueEngine.MaskPatientName(visit.Patient.Name), vnNow, "CHECKED_IN"), ct);

        await PublishAsync("BOOK_CHECKED_IN", visit.DoctorId, visit.Start, visit.BookingCode, actor,
            $"Đã tiếp đón bệnh nhân cho lịch {visit.BookingCode} · STT #{visit.QueueNumber:00}", ct);
        return AppResult.Ok(visit.Id);
    }

    public async Task<AppResult<BatchConfirmResultDto>> BatchConfirmDoctorVisitsAsync(ActorContext actor, DateOnly day, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Doctor || actor.DoctorId is null)
            return AppResult<BatchConfirmResultDto>.Fail(AppErrorCode.Forbidden, "Chỉ tài khoản Bác sĩ mới có thể xác nhận hàng loạt lịch của mình.");

        var utcNow = clock.GetUtcNow();
        var nowVn = BookingPolicy.ToVietnamNow(utcNow);
        var startDt = day.ToDateTime(TimeOnly.MinValue);
        var endDt = day.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var pendingVisits = await db.Visits
            .Where(v => v.DoctorId == actor.DoctorId.Value &&
                        v.Status == VisitStatus.Pending &&
                        v.Start >= startDt && v.Start < endDt)
            .OrderBy(v => v.Start)
            .ToListAsync(ct);

        int confirmed = 0, skipped = 0;
        var confirmedList = new List<VisitEntity>();

        foreach (var v in pendingVisits)
        {
            if (!BookingPolicy.CanConfirm(UserRole.Doctor, v.Status, v.Start, nowVn).Allowed)
            {
                skipped++;
                continue;
            }
            v.Status = VisitStatus.Confirmed;
            v.UpdatedAtUtc = utcNow.UtcDateTime;
            v.ConcurrencyStamp = Guid.NewGuid().ToString("N");
            confirmed++;
            confirmedList.Add(v);
        }

        if (confirmed > 0)
        {
            db.AuditLogs.Add(new AuditLogEntity
            {
                OccurredAtUtc = utcNow.UtcDateTime,
                ActorUserId = actor.UserId,
                ActorUserName = actor.UserName,
                ActorRole = actor.Role.ToString(),
                Action = "BOOK_CONFIRMED",
                EntityType = "Visit",
                EntityRef = $"BATCH-{day:yyyyMMdd}",
                Summary = $"Xác nhận hàng loạt {confirmed} lịch chờ ngày {day:dd/MM/yyyy}"
            });
            await db.SaveChangesAsync(ct);

            foreach (var v in confirmedList)
            {
                await NotifyPatientUserAsync(v.PatientId,
                    $"Lịch hẹn {v.BookingCode} đã được xác nhận",
                    $"Bác sĩ đã xác nhận lịch khám {v.Start:HH:mm dd/MM/yyyy}. Bấm để mở Phiếu hẹn QR.",
                    $"/Appointments/Ticket/{v.Id}", "success", ct);
            }

            await PublishAsync("BOOK_CONFIRMED", actor.DoctorId.Value, day.ToDateTime(new TimeOnly(8, 0)),
                $"BATCH-{day:yyyyMMdd}", actor, $"Bác sĩ vừa xác nhận nhanh {confirmed} lịch ngày {day:dd/MM}", ct);
        }

        return AppResult<BatchConfirmResultDto>.Ok(new BatchConfirmResultDto(confirmed, skipped));
    }

    public async Task<AppResult<PublicLookupResultDto>> PublicLookupAsync(string bookingCode, string phoneLast4, CancellationToken ct = default)
    {
        var code = (bookingCode ?? "").Trim().ToUpperInvariant();
        var digits = new string((phoneLast4 ?? "").Where(char.IsDigit).ToArray());
        if (string.IsNullOrWhiteSpace(code) || digits.Length != 4)
            return AppResult<PublicLookupResultDto>.Fail(AppErrorCode.Validation, "Vui lòng nhập đầy đủ mã lịch hẹn (CF-...) và đúng 4 chữ số cuối số điện thoại.");

        var visit = await db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .FirstOrDefaultAsync(v => v.BookingCode.ToUpper() == code, ct);

        if (visit is null)
            return AppResult<PublicLookupResultDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn khớp với mã và 4 số cuối điện thoại đã nhập.");

        var patientDigits = new string((visit.Patient.Phone ?? "").Where(char.IsDigit).ToArray());
        if (patientDigits.Length < 4 || !patientDigits.EndsWith(digits, StringComparison.Ordinal))
            return AppResult<PublicLookupResultDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn khớp với mã và 4 số cuối điện thoại đã nhập.");

        return AppResult<PublicLookupResultDto>.Ok(new PublicLookupResultDto(
            visit.BookingCode,
            visit.Status,
            visit.Start,
            visit.End,
            visit.Doctor.Name,
            visit.Doctor.Title,
            visit.Doctor.Specialty.Name,
            string.IsNullOrWhiteSpace(visit.Shift.ClinicRoom) ? visit.Doctor.ClinicRoom : visit.Shift.ClinicRoom,
            MaskPatientName(visit.Patient.Name),
            visit.CheckedInAtUtc.HasValue ? BookingPolicy.ToVietnamTime(visit.CheckedInAtUtc.Value) : null,
            visit.QueueNumber,
            visit.CompletedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(visit.CompletedAtUtc.Value) : null));
    }

    public async Task<AppResult<VisitDetailDto>> GetVisitForActorAsync(ActorContext actor, int visitId, CancellationToken ct = default)
    {
        var visit = await db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .FirstOrDefaultAsync(v => v.Id == visitId, ct);

        if (visit is null) return AppResult<VisitDetailDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch hẹn.");
        if (actor.Role == UserRole.Patient && visit.PatientId != actor.PatientId && visit.Patient.GuardianUserId != actor.UserId)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bạn không có quyền truy cập lịch hẹn này.");
        if (actor.Role == UserRole.Doctor && visit.DoctorId != actor.DoctorId)
            return AppResult<VisitDetailDto>.Fail(AppErrorCode.Forbidden, "Bạn không có quyền truy cập lịch hẹn của bác sĩ khác.");

        return AppResult<VisitDetailDto>.Ok(MapVisit(visit, visit.Patient, visit.Doctor, visit.Shift));
    }

    public async Task<IReadOnlyList<VisitDetailDto>> GetPatientVisitsAsync(ActorContext actor, CancellationToken ct = default)
    {
        if (actor.PatientId is null) return [];
        var list = await db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .Where(v => v.PatientId == actor.PatientId.Value || v.Patient.GuardianUserId == actor.UserId)
            .OrderByDescending(v => v.Start)
            .ToListAsync(ct);

        return list.Select(v => MapVisit(v, v.Patient, v.Doctor, v.Shift)).ToArray();
    }

    public async Task<AppResult<DoctorScheduleOverviewDto>> GetDoctorScheduleAsync(
        ActorContext actor,
        DateOnly fromDay,
        DateOnly toDay,
        string statusFilter = "all",
        CancellationToken ct = default)
    {
        if (actor.DoctorId is null) return AppResult<DoctorScheduleOverviewDto>.Fail(AppErrorCode.Forbidden, "Tài khoản không gắn với hồ sơ bác sĩ.");

        var doc = await db.Doctors.AsNoTracking()
            .Include(d => d.Specialty)
            .Include(d => d.UserAccount)
            .FirstOrDefaultAsync(d => d.Id == actor.DoctorId.Value, ct);
        if (doc is null) return AppResult<DoctorScheduleOverviewDto>.Fail(AppErrorCode.NotFound, "Không tìm thấy hồ sơ bác sĩ.");

        if (toDay < fromDay) (fromDay, toDay) = (toDay, fromDay);
        var now = BookingPolicy.ToVietnamNow(clock.GetUtcNow());
        var today = DateOnly.FromDateTime(now);
        var startDt = fromDay.ToDateTime(TimeOnly.MinValue);
        var endDt = toDay.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var allInRange = await db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .Where(v => v.DoctorId == doc.Id && v.Start >= startDt && v.Start < endDt)
            .OrderBy(v => v.Start)
            .ToListAsync(ct);

        var filtered = !string.IsNullOrWhiteSpace(statusFilter)
            && !string.Equals(statusFilter, "all", StringComparison.OrdinalIgnoreCase)
            && Enum.TryParse<VisitStatus>(statusFilter, ignoreCase: true, out var st)
            && Enum.IsDefined(st)
            ? allInRange.Where(v => v.Status == st).ToList()
            : allInRange;

        var todayStart = today.ToDateTime(TimeOnly.MinValue);
        var todayEnd = today.AddDays(1).ToDateTime(TimeOnly.MinValue);
        int todayCount = await db.Visits.CountAsync(v =>
            v.DoctorId == doc.Id && v.Start >= todayStart && v.Start < todayEnd &&
            (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress), ct);
        int upcomingShifts = await db.Shifts.CountAsync(s =>
            s.DoctorId == doc.Id && s.Start >= todayStart && s.Start < today.AddDays(7).ToDateTime(TimeOnly.MinValue), ct);

        var docDto = new DoctorDto(doc.Id, doc.SpecialtyId, doc.Specialty.Name, doc.Name, doc.Title, doc.YearsExperience, doc.ClinicRoom, doc.Bio, doc.IsActive, doc.UserAccount?.UserName, doc.ConcurrencyStamp);

        return AppResult<DoctorScheduleOverviewDto>.Ok(new DoctorScheduleOverviewDto(
            docDto,
            fromDay,
            toDay,
            now,
            todayCount,
            allInRange.Count(v => v.Status == VisitStatus.Pending),
            allInRange.Count(v => v.Status == VisitStatus.Confirmed),
            upcomingShifts,
            filtered.Select(v => MapVisit(v, v.Patient, v.Doctor, v.Shift)).ToArray(),
            allInRange.Count(v => v.Status == VisitStatus.InProgress),
            allInRange.Count(v => v.Status == VisitStatus.Completed),
            allInRange.Count(v => v.Status == VisitStatus.NoShow)));
    }

    public async Task<IReadOnlyList<VisitDetailDto>> GetAdminAppointmentsAsync(AppointmentFilterQuery query, CancellationToken ct = default)
    {
        var fromDay = query.FromDay;
        var toDay = query.ToDay;
        if (toDay < fromDay) (fromDay, toDay) = (toDay, fromDay);

        var startDt = fromDay.ToDateTime(TimeOnly.MinValue);
        var endDt = toDay.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var q = db.Visits.AsNoTracking()
            .Include(v => v.Patient)
            .Include(v => v.Doctor).ThenInclude(d => d.Specialty)
            .Include(v => v.Shift)
            .Where(v => v.Start >= startDt && v.Start < endDt);

        if (query.SpecialtyId.HasValue) q = q.Where(v => v.Doctor.SpecialtyId == query.SpecialtyId.Value);
        if (query.DoctorId.HasValue) q = q.Where(v => v.DoctorId == query.DoctorId.Value);
        if (!string.IsNullOrWhiteSpace(query.Status)
            && !string.Equals(query.Status, "all", StringComparison.OrdinalIgnoreCase)
            && Enum.TryParse<VisitStatus>(query.Status, ignoreCase: true, out var st)
            && Enum.IsDefined(st))
        {
            q = q.Where(v => v.Status == st);
        }

        var list = await q.OrderByDescending(v => v.Start).ThenByDescending(v => v.Id).ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(query.Query))
        {
            var term = query.Query.Trim();
            list = list.Where(v =>
                v.BookingCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.Patient.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.Patient.Phone.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.Doctor.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        list = query.SortBy switch
        {
            "start_asc" => list.OrderBy(v => v.Start).ThenBy(v => v.Id).ToList(),
            "score_desc" => list.OrderByDescending(v => v.MatchScore).ThenByDescending(v => v.Start).ToList(),
            "status" => list.OrderBy(v => v.Status).ThenByDescending(v => v.Start).ToList(),
            "updated_desc" => list.OrderByDescending(v => v.UpdatedAtUtc).ToList(),
            _ => list.OrderByDescending(v => v.Start).ThenByDescending(v => v.Id).ToList()
        };

        return list.Select(v => MapVisit(v, v.Patient, v.Doctor, v.Shift)).ToArray();
    }

    private async Task AcquireSqlServerDoctorLocksAsync(int[] orderedDoctorIds, CancellationToken ct)
    {
        if (!db.Database.IsSqlServer()) return;
        foreach (var doctorId in orderedDoctorIds)
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT Id FROM careflow.Doctor WITH (UPDLOCK, HOLDLOCK) WHERE Id = {doctorId}", ct);
        }
    }

    private Task PublishAsync(string eventType, int doctorId, DateTime slotStart, string bookingCode, ActorContext actor, string summary, CancellationToken ct)
    {
        var utcNow = clock.GetUtcNow();
        return realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
            eventType,
            doctorId,
            slotStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            bookingCode,
            actor.FullName,
            actor.Role.ToString(),
            summary,
            BookingPolicy.ToVietnamNow(utcNow),
            utcNow.ToUnixTimeMilliseconds()), ct);
    }

    private async Task NotifyPatientUserAsync(int patientId, string title, string body, string link, string cat, CancellationToken ct)
    {
        if (notifications is null) return;
        var uid = await db.AppUsers.AsNoTracking().Where(u => u.PatientId == patientId).Select(u => (int?)u.Id).FirstOrDefaultAsync(ct);
        uid ??= await db.Patients.AsNoTracking().Where(p => p.Id == patientId).Select(p => p.GuardianUserId).FirstOrDefaultAsync(ct);
        if (uid.HasValue) await notifications.CreateAndPublishAsync(uid.Value, title, body, link, cat, ct);
    }

    private async Task NotifyDoctorUserAsync(int doctorId, string title, string body, string link, string cat, CancellationToken ct)
    {
        if (notifications is null) return;
        var uid = await db.AppUsers.AsNoTracking().Where(u => u.DoctorId == doctorId).Select(u => (int?)u.Id).FirstOrDefaultAsync(ct);
        if (uid.HasValue) await notifications.CreateAndPublishAsync(uid.Value, title, body, link, cat, ct);
    }

    private static string MaskPatientName(string name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "***";
        if (parts.Length == 1) return parts[0][0] + "***";
        return $"{parts[0]} *** {parts[^1]}";
    }

    private static VisitDetailDto MapVisit(VisitEntity v, PatientEntity p, DoctorEntity d, ShiftEntity s) => new(
        v.Id, v.BookingCode, v.PatientId, p.Name, p.Phone, p.Gender, p.DateOfBirth,
        v.DoctorId, d.Name, d.Title, d.SpecialtyId, d.Specialty.Name, v.ShiftId,
        string.IsNullOrWhiteSpace(s.ClinicRoom) ? d.ClinicRoom : s.ClinicRoom,
        v.Start, v.End, v.PreferredAt, v.Status, v.Reason, v.CancelReason, v.MatchScore,
        BookingPolicy.ToVietnamTime(v.CreatedAtUtc),
        BookingPolicy.ToVietnamTime(v.UpdatedAtUtc),
        v.ConcurrencyStamp,
        v.CheckedInAtUtc.HasValue ? BookingPolicy.ToVietnamTime(v.CheckedInAtUtc.Value) : null,
        v.QueueNumber, v.Rating, v.RatingComment,
        v.StartedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(v.StartedAtUtc.Value) : null,
        v.CompletedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(v.CompletedAtUtc.Value) : null,
        v.Diagnosis, v.DoctorAdvice, v.FollowUpDate);
}
