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

public sealed class NotificationUseCase(
    CareFlowDbContext db,
    IRealtimeNotifier realtime,
    TimeProvider clock) : INotificationUseCase
{
    public async Task<IReadOnlyList<NotificationDto>> GetForUserAsync(ActorContext actor, int take = 25, CancellationToken ct = default)
    {
        var list = await db.Notifications.AsNoTracking()
            .Where(n => n.UserId == actor.UserId)
            .OrderByDescending(n => n.CreatedAtUtc)
            .ThenByDescending(n => n.Id)
            .Take(Math.Clamp(take, 5, 100))
            .ToListAsync(ct);

        return list.Select(n => new NotificationDto(
            n.Id, n.Title, n.Body, n.LinkUrl, n.Category, n.IsRead,
            BookingPolicy.ToVietnamTime(n.CreatedAtUtc))).ToArray();
    }

    public Task<int> GetUnreadCountAsync(ActorContext actor, CancellationToken ct = default) =>
        db.Notifications.AsNoTracking().CountAsync(n => n.UserId == actor.UserId && !n.IsRead, ct);

    public async Task<AppResult> MarkAsReadAsync(ActorContext actor, int notificationId, CancellationToken ct = default)
    {
        var item = await db.Notifications.FirstOrDefaultAsync(n => n.Id == notificationId && n.UserId == actor.UserId, ct);
        if (item is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy thông báo.");
        if (!item.IsRead)
        {
            item.IsRead = true;
            await db.SaveChangesAsync(ct);
        }
        return AppResult.Ok(item.Id);
    }

    public async Task<AppResult> MarkAllAsReadAsync(ActorContext actor, CancellationToken ct = default)
    {
        var unread = await db.Notifications.Where(n => n.UserId == actor.UserId && !n.IsRead).ToListAsync(ct);
        foreach (var n in unread) n.IsRead = true;
        if (unread.Count > 0) await db.SaveChangesAsync(ct);
        return AppResult.Ok();
    }

    public async Task CreateAndPublishAsync(int userId, string title, string body, string? linkUrl, string category, CancellationToken ct = default)
    {
        var utcNow = clock.GetUtcNow();
        var entity = new NotificationEntity
        {
            UserId = userId,
            Title = title,
            Body = body,
            LinkUrl = linkUrl,
            Category = string.IsNullOrWhiteSpace(category) ? "info" : category,
            IsRead = false,
            CreatedAtUtc = utcNow.UtcDateTime
        };
        db.Notifications.Add(entity);
        await db.SaveChangesAsync(ct);

        await realtime.PublishUserNotificationAsync(new UserNotificationEvent(
            entity.Id, userId, entity.Title, entity.Body, entity.LinkUrl, entity.Category,
            BookingPolicy.ToVietnamNow(utcNow)), ct);
    }
}

public sealed class WaitlistUseCase(
    CareFlowDbContext db,
    INotificationUseCase notifications,
    TimeProvider clock) : IWaitlistUseCase
{
    public async Task<AppResult<WaitlistEntryDto>> JoinAsync(ActorContext actor, JoinWaitlistCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role != UserRole.Patient || actor.PatientId is null)
            return AppResult<WaitlistEntryDto>.Fail(AppErrorCode.Forbidden, "Chỉ tài khoản Bệnh nhân mới có thể đăng ký hàng chờ tự động.");

        var today = DateOnly.FromDateTime(BookingPolicy.ToVietnamNow(clock.GetUtcNow()));
        if (cmd.TargetDay < today)
            return AppResult<WaitlistEntryDto>.Fail(AppErrorCode.Validation, "Không thể đăng ký hàng chờ cho ngày đã qua.");

        var spec = await db.Specialties.AsNoTracking().FirstOrDefaultAsync(s => s.Id == cmd.SpecialtyId, ct);
        if (spec is null) return AppResult<WaitlistEntryDto>.Fail(AppErrorCode.NotFound, "Chuyên khoa không tồn tại.");

        DoctorEntity? doctor = null;
        if (cmd.DoctorId.HasValue)
        {
            doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == cmd.DoctorId.Value && d.SpecialtyId == cmd.SpecialtyId && d.IsActive, ct);
            if (doctor is null) return AppResult<WaitlistEntryDto>.Fail(AppErrorCode.NotFound, "Bác sĩ không thuộc chuyên khoa đã chọn.");
        }

        bool duplicate = await db.WaitlistEntries.AnyAsync(w =>
            w.PatientId == actor.PatientId.Value &&
            w.SpecialtyId == cmd.SpecialtyId &&
            w.DoctorId == cmd.DoctorId &&
            w.TargetDay == cmd.TargetDay &&
            w.Status == "Waiting", ct);
        if (duplicate)
            return AppResult<WaitlistEntryDto>.Fail(AppErrorCode.Conflict, "Bạn đã đăng ký hàng chờ cho chuyên khoa và ngày khám này rồi.");

        var utcNow = clock.GetUtcNow().UtcDateTime;
        var entry = new WaitlistEntryEntity
        {
            PatientId = actor.PatientId.Value,
            SpecialtyId = cmd.SpecialtyId,
            DoctorId = cmd.DoctorId,
            TargetDay = cmd.TargetDay,
            PreferredSession = cmd.PreferredSession.ToString(),
            Status = "Waiting",
            CreatedAtUtc = utcNow
        };
        db.WaitlistEntries.Add(entry);
        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "WAITLIST_JOINED",
            EntityType = "Waitlist",
            EntityRef = $"WL-{cmd.TargetDay:yyyyMMdd}",
            Summary = $"Đăng ký hàng chờ {spec.Name}{(doctor is not null ? $" · {doctor.Name}" : "")} ngày {cmd.TargetDay:dd/MM/yyyy}"
        });
        await db.SaveChangesAsync(ct);

        return AppResult<WaitlistEntryDto>.Ok(new WaitlistEntryDto(
            entry.Id, entry.PatientId, actor.FullName, spec.Id, spec.Name,
            doctor?.Id, doctor?.Name, entry.TargetDay, cmd.PreferredSession,
            entry.Status, BookingPolicy.ToVietnamTime(entry.CreatedAtUtc), null));
    }

    public async Task<IReadOnlyList<WaitlistEntryDto>> GetMineAsync(ActorContext actor, CancellationToken ct = default)
    {
        if (actor.PatientId is null) return [];
        var list = await db.WaitlistEntries.AsNoTracking()
            .Include(w => w.Patient)
            .Include(w => w.Specialty)
            .Include(w => w.Doctor)
            .Where(w => w.PatientId == actor.PatientId.Value)
            .OrderByDescending(w => w.CreatedAtUtc)
            .ToListAsync(ct);

        return list.Select(w => new WaitlistEntryDto(
            w.Id, w.PatientId, w.Patient.Name, w.SpecialtyId, w.Specialty.Name,
            w.DoctorId, w.Doctor?.Name, w.TargetDay,
            Enum.TryParse<DaySession>(w.PreferredSession, out var sess) ? sess : DaySession.All,
            w.Status, BookingPolicy.ToVietnamTime(w.CreatedAtUtc),
            w.NotifiedAtUtc.HasValue ? BookingPolicy.ToVietnamTime(w.NotifiedAtUtc.Value) : null)).ToArray();
    }

    public async Task<AppResult> CancelAsync(ActorContext actor, int waitlistId, CancellationToken ct = default)
    {
        var entry = await db.WaitlistEntries.FirstOrDefaultAsync(w => w.Id == waitlistId, ct);
        if (entry is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy yêu cầu hàng chờ.");
        if (actor.Role == UserRole.Patient && entry.PatientId != actor.PatientId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bạn không có quyền hủy yêu cầu hàng chờ của người khác.");

        entry.Status = "Cancelled";
        await db.SaveChangesAsync(ct);
        return AppResult.Ok(entry.Id);
    }

    public async Task<int> NotifyMatchingWaitersAsync(int specialtyId, int doctorId, string doctorName, DateTime freedSlotStart, CancellationToken ct = default)
    {
        var targetDay = DateOnly.FromDateTime(freedSlotStart);
        var slotSession = freedSlotStart.Hour < 12 ? DaySession.Morning : DaySession.Afternoon;

        var waiters = await db.WaitlistEntries
            .Where(w => w.SpecialtyId == specialtyId &&
                        w.TargetDay == targetDay &&
                        w.Status == "Waiting" &&
                        (w.DoctorId == null || w.DoctorId == doctorId))
            .OrderBy(w => w.CreatedAtUtc)
            .ToListAsync(ct);

        if (waiters.Count == 0) return 0;

        var inv = CultureInfo.InvariantCulture;
        var utcNow = clock.GetUtcNow().UtcDateTime;
        var patientIds = waiters.Select(w => w.PatientId).Distinct().ToArray();
        var userByPatient = await db.AppUsers.AsNoTracking()
            .Where(u => u.PatientId != null && patientIds.Contains(u.PatientId.Value))
            .ToDictionaryAsync(u => u.PatientId!.Value, u => u.Id, ct);

        int notifiedCount = 0;
        var slotHm = freedSlotStart.ToString("HH:mm", inv);
        var dayIso = targetDay.ToString("yyyy-MM-dd", inv);
        var link = $"/?specialtyId={specialtyId}&doctorId={doctorId}&day={dayIso}&preferredTime={slotHm}";

        foreach (var w in waiters)
        {
            if (Enum.TryParse<DaySession>(w.PreferredSession, out var prefSess) &&
                prefSess != DaySession.All && prefSess != slotSession)
            {
                continue;
            }

            w.Status = "Notified";
            w.NotifiedAtUtc = utcNow;
            notifiedCount++;

            if (userByPatient.TryGetValue(w.PatientId, out var userId))
            {
                await notifications.CreateAndPublishAsync(
                    userId,
                    "Có khung giờ trống mới từ Hàng chờ!",
                    $"Khung {slotHm} ngày {targetDay:dd/MM/yyyy} với {doctorName} vừa trống. Bấm để đặt ngay trước khi hết chỗ.",
                    link,
                    "success",
                    ct);
            }
        }

        if (notifiedCount > 0) await db.SaveChangesAsync(ct);
        return notifiedCount;
    }
}

public sealed class BlockoutUseCase(
    CareFlowDbContext db,
    KeyedAsyncLock keyedLock,
    IRealtimeNotifier realtime,
    TimeProvider clock) : IBlockoutUseCase
{
    public async Task<IReadOnlyList<DoctorBlockoutDto>> GetBlockoutsAsync(int? doctorId, DateOnly fromDay, CancellationToken ct = default)
    {
        var startDt = fromDay.ToDateTime(TimeOnly.MinValue);
        var q = db.DoctorBlockouts.AsNoTracking()
            .Include(b => b.Doctor).ThenInclude(d => d.Specialty)
            .Where(b => b.End >= startDt);
        if (doctorId.HasValue) q = q.Where(b => b.DoctorId == doctorId.Value);

        var list = await q.OrderBy(b => b.Start).ToListAsync(ct);
        return list.Select(b => new DoctorBlockoutDto(
            b.Id, b.DoctorId, b.Doctor.Name, b.Doctor.Specialty.Name,
            b.Start, b.End, b.Reason, BookingPolicy.ToVietnamTime(b.CreatedAtUtc))).ToArray();
    }

    public async Task<AppResult> CreateBlockoutAsync(ActorContext actor, CreateBlockoutCommand cmd, CancellationToken ct = default)
    {
        if (actor.Role is not (UserRole.Admin or UserRole.Doctor))
            return AppResult.Fail(AppErrorCode.Forbidden, "Chỉ Quản trị viên hoặc Bác sĩ mới có quyền chặn khung giờ bác sĩ.");

        int doctorId = actor.Role == UserRole.Doctor ? (actor.DoctorId ?? 0) : cmd.DoctorId;
        if (actor.Role == UserRole.Doctor && cmd.DoctorId != 0 && cmd.DoctorId != doctorId)
            return AppResult.Fail(AppErrorCode.Forbidden, "Bác sĩ chỉ có thể đăng ký nghỉ/chặn giờ cho chính mình.");

        var doctor = await db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy bác sĩ.");

        var start = DateTime.SpecifyKind(cmd.Day.ToDateTime(cmd.StartTime), DateTimeKind.Unspecified);
        var end = DateTime.SpecifyKind(cmd.Day.ToDateTime(cmd.EndTime), DateTimeKind.Unspecified);
        if (end <= start)
            return AppResult.Fail(AppErrorCode.Validation, "Giờ kết thúc phải lớn hơn giờ bắt đầu.");

        var reason = string.IsNullOrWhiteSpace(cmd.Reason) ? "Lịch nghỉ / họp chuyên môn" : cmd.Reason.Trim();

        using var _ = await keyedLock.AcquireAsync([$"doctor:{doctorId}"], ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        if (db.Database.IsSqlServer())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT Id FROM careflow.Doctor WITH (UPDLOCK, HOLDLOCK) WHERE Id = {doctorId}", ct);
        }

        int impactedVisits = await db.Visits.CountAsync(v =>
            v.DoctorId == doctorId &&
            (v.Status == VisitStatus.Pending || v.Status == VisitStatus.Confirmed || v.Status == VisitStatus.InProgress) &&
            v.Start < end && v.End > start, ct);

        if (impactedVisits > 0)
        {
            await tx.RollbackAsync(ct);
            return AppResult.Fail(AppErrorCode.PolicyViolation,
                $"Không thể chặn khung giờ này vì đang có {impactedVisits} lịch hẹn đang giữ chỗ. Vui lòng đổi hoặc hủy các lịch liên quan trước.");
        }

        var utcNow = clock.GetUtcNow();
        var entity = new DoctorBlockoutEntity
        {
            DoctorId = doctorId,
            Start = start,
            End = end,
            Reason = reason,
            CreatedByUserId = actor.UserId,
            CreatedAtUtc = utcNow.UtcDateTime
        };
        db.DoctorBlockouts.Add(entity);
        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow.UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "BLOCKOUT_CREATED",
            EntityType = "Shift",
            EntityRef = $"DOC-{doctorId}",
            Summary = $"Chặn khung giờ {doctor.Name}: {start:HH:mm}-{end:HH:mm dd/MM/yyyy} ({reason})"
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
            "BLOCKOUT_CREATED", doctorId, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null,
            actor.FullName, actor.Role.ToString(),
            $"{doctor.Name} tạm chặn khung {start:HH:mm}-{end:HH:mm dd/MM}",
            BookingPolicy.ToVietnamNow(utcNow), utcNow.ToUnixTimeMilliseconds()), ct);

        return AppResult.Ok(entity.Id);
    }

    public async Task<AppResult> DeleteBlockoutAsync(ActorContext actor, int blockoutId, CancellationToken ct = default)
    {
        var entity = await db.DoctorBlockouts.FirstOrDefaultAsync(b => b.Id == blockoutId, ct);
        if (entity is null) return AppResult.Fail(AppErrorCode.NotFound, "Không tìm thấy lịch chặn giờ.");
        if (actor.Role is not (UserRole.Admin or UserRole.Doctor) || (actor.Role == UserRole.Doctor && entity.DoctorId != actor.DoctorId))
            return AppResult.Fail(AppErrorCode.Forbidden, "Bạn không có quyền xóa lịch chặn giờ này.");

        var docId = entity.DoctorId;
        var start = entity.Start;
        var utcNow = clock.GetUtcNow();
        db.DoctorBlockouts.Remove(entity);
        db.AuditLogs.Add(new AuditLogEntity
        {
            OccurredAtUtc = utcNow.UtcDateTime,
            ActorUserId = actor.UserId,
            ActorUserName = actor.UserName,
            ActorRole = actor.Role.ToString(),
            Action = "BLOCKOUT_DELETED",
            EntityType = "Shift",
            EntityRef = $"DOC-{docId}",
            Summary = $"Gỡ bỏ lịch chặn giờ ngày {start:dd/MM/yyyy HH:mm}"
        });
        await db.SaveChangesAsync(ct);

        await realtime.PublishScheduleChangedAsync(new ScheduleChangedEvent(
            "BLOCKOUT_DELETED", docId, start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null,
            actor.FullName, actor.Role.ToString(),
            $"Đã mở lại khung giờ sau khi gỡ lịch chặn ({start:dd/MM})",
            BookingPolicy.ToVietnamNow(utcNow), utcNow.ToUnixTimeMilliseconds()), ct);

        return AppResult.Ok(blockoutId);
    }
}

public sealed class QuickSearchUseCase(CareFlowDbContext db) : IQuickSearchUseCase
{
    public async Task<IReadOnlyList<QuickSearchItemDto>> SearchAsync(ActorContext actor, string query, CancellationToken ct = default)
    {
        var results = new List<QuickSearchItemDto>();
        var term = (query ?? "").Trim();

        // Quick navigation commands matching role
        var navCommands = actor.Role switch
        {
            UserRole.Admin => new (string Title, string Sub, string Url, string Badge)[]
            {
                ("Tổng quan & Thống kê", "Số liệu khám theo ngày, khung giờ đông và hiệu suất bác sĩ", "/Admin/Dashboard", "Trang"),
                ("Quản lý lịch hẹn", "Tra cứu, xác nhận, đổi giờ và hủy lịch khám", "/Admin/Appointments", "Trang"),
                ("Tiếp đón bệnh nhân", "Nhập mã hoặc quét mã QR phiếu hẹn và cấp số thứ tự", "/Staff/CheckIn", "Tiếp đón"),
                ("Bảng gọi số phòng chờ", "Theo dõi số thứ tự đang khám tại các phòng", "/QueueBoard", "Màn hình"),
                ("Ca làm việc & Lịch nghỉ", "Khai báo ca khám, tạo nhiều ca và đăng ký lịch nghỉ", "/Admin/Shifts", "Trang"),
                ("Hồ sơ bệnh nhân", "Tra cứu thông tin và lịch sử khám của bệnh nhân", "/Admin/Patients", "Trang"),
                ("Quản lý bác sĩ", "Cập nhật phòng khám, học vị và tài khoản bác sĩ", "/Admin/Doctors", "Trang"),
                ("Chuyên khoa", "Quản lý danh mục chuyên khoa của phòng khám", "/Admin/Specialties", "Trang"),
                ("Nhắc lịch tự động", "Danh sách thông báo nhắc khám trước 24 giờ và 2 giờ", "/Admin/Outbox", "Tự động"),
                ("Sao lưu & Dữ liệu", "Tải bản sao lưu dữ liệu và đặt lại dữ liệu hệ thống", "/Admin/SystemTools", "Hệ thống"),
                ("Lịch sử thao tác", "Theo dõi các thay đổi lịch hẹn và dữ liệu trong hệ thống", "/Admin/AuditLogs", "Trang")
            },
            UserRole.Receptionist => new (string Title, string Sub, string Url, string Badge)[]
            {
                ("Tiếp đón & Cấp số", "Tiếp đón bệnh nhân có lịch hẹn hoặc khách vãng lai và cấp số thứ tự", "/Staff/CheckIn", "Tiếp đón"),
                ("Bảng gọi số", "Theo dõi số thứ tự đang khám và danh sách chờ tại các phòng", "/QueueBoard", "Màn hình"),
                ("Quản lý lịch hẹn", "Tra cứu, xác nhận, đổi giờ và hủy lịch khám cho bệnh nhân", "/Admin/Appointments", "Trang"),
                ("Hồ sơ bệnh nhân", "Tra cứu thông tin, tạo mới và cập nhật hồ sơ bệnh nhân", "/Admin/Patients", "Trang"),
                ("Đặt lịch hộ", "Tìm khung giờ trống và đặt lịch khám hộ bệnh nhân", "/", "Đặt lịch"),
                ("Hồ sơ cá nhân", "Cập nhật thông tin hiển thị và đổi mật khẩu", "/Account/Profile", "Trang")
            },
            UserRole.Doctor => new (string Title, string Sub, string Url, string Badge)[]
            {
                ("Lịch khám hôm nay", "Xem danh sách bệnh nhân trong ngày và xác nhận lịch", "/Doctor/Schedule", "Trang"),
                ("Tiếp đón bệnh nhân", "Tiếp đón nhanh bằng mã phiếu hẹn hoặc mã QR", "/Staff/CheckIn", "Tiếp đón"),
                ("Bảng gọi số phòng chờ", "Theo dõi lượt chờ khám tại từng phòng", "/QueueBoard", "Màn hình"),
                ("Ca làm việc & Lịch nghỉ", "Quản lý ca khám và chặn khung giờ họp hoặc nghỉ", "/Doctor/Shifts", "Trang"),
                ("Hồ sơ cá nhân", "Cập nhật thông tin hiển thị và đổi mật khẩu", "/Account/Profile", "Trang")
            },
            _ => new (string Title, string Sub, string Url, string Badge)[]
            {
                ("Tìm & đặt giờ khám", "Chọn chuyên khoa, ngày khám và giờ phù hợp nhất", "/", "Trang"),
                ("Lịch hẹn của tôi", "Xem phiếu hẹn QR, tải lịch, đánh giá và đổi hoặc hủy lịch", "/Appointments", "Trang"),
                ("Hồ sơ người thân", "Quản lý thành viên gia đình để đặt lịch khám hộ", "/Account/Family", "Gia đình"),
                ("Bảng gọi số phòng chờ", "Theo dõi lượt khám trực tiếp tại phòng chờ", "/QueueBoard", "Màn hình"),
                ("Đội ngũ bác sĩ", "Xem thông tin bác sĩ và lịch trống trong 7 ngày tới", "/Doctors", "Trang"),
                ("Tra cứu mã hẹn", "Kiểm tra nhanh trạng thái phiếu hẹn bằng mã đặt khám", "/Lookup", "Trang")
            }
        };

        foreach (var cmd in navCommands)
        {
            if (term.Length == 0 ||
                cmd.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                cmd.Sub.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                results.Add(new QuickSearchItemDto("Điều hướng nhanh", cmd.Title, cmd.Sub, cmd.Url, cmd.Badge));
            }
        }

        if (term.Length < 2) return results.Take(8).ToArray();

        // Role-scoped entity search
        if (actor.Role is UserRole.Admin or UserRole.Receptionist)
        {
            var visits = await db.Visits.AsNoTracking()
                .Include(v => v.Patient).Include(v => v.Doctor)
                .OrderByDescending(v => v.Start).Take(300).ToListAsync(ct);

            foreach (var v in visits.Where(v =>
                v.BookingCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.Patient.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.Patient.Phone.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(5))
            {
                results.Add(new QuickSearchItemDto(
                    "Lịch hẹn",
                    $"{v.BookingCode} · {v.Patient.Name}",
                    $"{v.Start:HH:mm dd/MM/yyyy} · {v.Doctor.Name}",
                    $"/Appointments/Ticket/{v.Id}",
                    FormatStatusVi(v.Status)));
            }

            var patients = await db.Patients.AsNoTracking().OrderByDescending(p => p.Id).Take(200).ToListAsync(ct);
            foreach (var p in patients.Where(p =>
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                p.Phone.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(4))
            {
                results.Add(new QuickSearchItemDto(
                    "Bệnh nhân",
                    p.Name,
                    $"{p.Phone} · {p.Address}",
                    $"/Admin/Patients?q={Uri.EscapeDataString(p.Name)}",
                    "Hồ sơ"));
            }

            if (actor.Role == UserRole.Admin)
            {
                var doctors = await db.Doctors.AsNoTracking().Include(d => d.Specialty).ToListAsync(ct);
                foreach (var d in doctors.Where(d =>
                    d.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    d.Specialty.Name.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(3))
                {
                    results.Add(new QuickSearchItemDto(
                        "Bác sĩ",
                        d.Name,
                        $"{d.Specialty.Name} · {d.ClinicRoom}",
                        $"/Admin/Shifts?doctorId={d.Id}",
                        d.ClinicRoom));
                }
            }
        }
        else if (actor.Role == UserRole.Doctor && actor.DoctorId.HasValue)
        {
            var myVisits = await db.Visits.AsNoTracking()
                .Include(v => v.Patient)
                .Where(v => v.DoctorId == actor.DoctorId.Value)
                .OrderByDescending(v => v.Start).Take(150).ToListAsync(ct);

            foreach (var v in myVisits.Where(v =>
                v.BookingCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.Patient.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                v.Patient.Phone.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(6))
            {
                results.Add(new QuickSearchItemDto(
                    "Lịch khám của tôi",
                    $"{v.BookingCode} · {v.Patient.Name}",
                    $"{v.Start:HH:mm dd/MM/yyyy} · SĐT {v.Patient.Phone}",
                    $"/Appointments/Ticket/{v.Id}",
                    FormatStatusVi(v.Status)));
            }
        }

        return results.Take(12).ToArray();
    }

    private static string FormatStatusVi(VisitStatus status) => status switch
    {
        VisitStatus.Confirmed => "Đã xác nhận",
        VisitStatus.Pending => "Chờ xác nhận",
        VisitStatus.InProgress => "Đang khám",
        VisitStatus.Completed => "Đã hoàn tất",
        VisitStatus.NoShow => "Vắng mặt",
        _ => "Đã hủy"
    };
}
